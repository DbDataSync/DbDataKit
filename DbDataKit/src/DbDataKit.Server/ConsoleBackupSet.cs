using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.State.Engines.Housekeeping;
using DbDataKit.Trust;
using DbDataKit.Web;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>The input of <c>backup-set show</c>.</summary>
public sealed record BackupSetShowInput;

/// <summary>The input of <c>backup-set set</c>.</summary>
public sealed record BackupSetSetInput(
    [property: Description("The set's folder for servers run as programs, an absolute path such as /srv/dbdatakit-backups; each server writes into its own subfolder of it. Empty: only the servers under the host service write, each machine into /etc/dbdatakit/backups.")] string? Directory,
    [property: Description("How often each server writes a snapshot, in hours (above zero; 24 when left out).")] double? EveryHours = null,
    [property: Description("How many snapshots each server keeps: the newest (at least 1; 7 when left out).")] int? Keep = null);

/// <summary>The backup set as the console holds it.</summary>
public sealed record BackupSetShown(
    [property: Description("The set's folder for servers run as programs; null when none is named.")] string? Directory,
    [property: Description("How often each server writes a snapshot, in hours.")] double EveryHours,
    [property: Description("How many snapshots each server keeps.")] int Keep,
    [property: Description("Under the host service, the folder of the machine each server's part of the set is in, whatever the directory says.")] string HostFolder,
    [property: Description("Why backup.yml does not read, naming the file; null when it reads. While it does not read, the servers keep the copy they hold.")] string? Problem);

/// <summary>
/// The suite's one backup set (<see cref="BackupSet"/>): the file <c>backup.yml</c> of the console's configuration repository, and its copy in each
/// Gateway's, Runner's and Workspace's configuration folder, which reaches each server with the rest of its folder. The console reads its own file
/// in place. A change is committed in the name of the person who made it.
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
public sealed class ConsoleBackupSet(ConsoleConfigRepository config, ConsoleInstances instances)
{
    /// <summary>The console's short name, its subfolder of the set.</summary>
    public const string Service = "console";

    private readonly Lock _lock = new();

    /// <summary>The file in the console's repository.</summary>
    public string File => Path.Combine(config.Directory, BackupSet.FileName);

    /// <summary>The set and whether it reads, for the screen.</summary>
    public BackupSetShown Show()
    {
        BackupSet set;
        string? problem = null;
        try { set = BackupSet.ReadIn(config.Directory) ?? BackupSet.Defaults; }
        catch (BackupSetException ex)
        {
            // recovery: the screen shows the problem and the defaults; a save replaces the file
            problem = ex.Message;
            set = BackupSet.Defaults;
        }
        return new BackupSetShown(set.Directory, set.Every.TotalHours, set.Keep, HostFolder, problem);
    }

    /// <summary>The folder of a machine the host service keeps its part of the set in: <c>/etc/dbdatakit/backups</c>.</summary>
    public static string HostFolder => DbDataKit.Hosting.Startup.HostFolderNames.DefaultRoot + "/" + DbDataKit.Hosting.Startup.HostFolderNames.BackupsFolder;

    /// <summary>Stores <paramref name="set"/> in the console's repository and in each server's folder, committed in <paramref name="actor"/>'s name.</summary>
    public BackupSet Save(BackupSet set, ConfigActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(set);
        // the file's own reader checks what is saved, so a set saved here is one every server reads
        var text = set.Write();
        var read = BackupSet.Parse(text, BackupSet.FileName);
        lock (_lock)
        {
            System.IO.File.WriteAllText(File, text);
            var written = new List<string> { File };
            written.AddRange(WriteCopies(text));
            config.Commit(written, $"Set the backup set: {Describe(read)}", actor);
        }
        return read;
    }

    /// <summary>
    /// Brings the copy in each Gateway's, Runner's and Workspace's configuration folder in line with the console's file, and commits what it changed: a
    /// server that joined since the last save gets its copy here. Called before each pass of the configuration's distribution. Nothing is copied while
    /// the console has no file or its file does not read.
    /// </summary>
    public void KeepCopies()
    {
        lock (_lock)
        {
            if (!System.IO.File.Exists(File)) return;
            var text = System.IO.File.ReadAllText(File);
            try { _ = BackupSet.Parse(text, File); }
            catch (BackupSetException)
            {
                // recovery: the screen names the problem; the servers keep the copy they hold
                return;
            }
            var written = WriteCopies(text);
            if (written.Count > 0) config.Commit(written, "Copy the backup set into the servers' configuration folders", ConfigActor.Console);
        }
    }

    private List<string> WriteCopies(string text)
    {
        var written = new List<string>();
        foreach (var server in instances.All().Where(i => i.Kind is SuiteKinds.Runner or SuiteKinds.Gateway or SuiteKinds.Workspace))
        {
            var copy = Path.Combine(config.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), server.InstanceId, BackupSet.FileName);
            if (System.IO.File.Exists(copy) && System.IO.File.ReadAllText(copy) == text) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            System.IO.File.WriteAllText(copy, text);
            written.Add(copy);
        }
        return written;
    }

    /// <summary>The set in words, for a commit and the operations' answer.</summary>
    public static string Describe(BackupSet set) =>
        $"{(set.Directory is { } directory ? $"servers run as programs write into {directory}, " : "")}a snapshot every {set.Every.TotalHours.ToString("0.##", CultureInfo.InvariantCulture)} hours, the newest {set.Keep.ToString(CultureInfo.InvariantCulture)} kept";
}

/// <summary>
/// The backup set as operations, for the Restore page's card and agents: <c>backup-set show</c> (viewer) and <c>backup-set set</c> (administrator).
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
/// <param name="set">The console's set; null only to describe the operations with no console running.</param>
public sealed class ConsoleBackupSetOperations(ConsoleBackupSet? set)
{
    public Operation<BackupSetShowInput, BackupSetShown> Show => new("backup-set", "show",
        "Shows the suite's backup set: the folder servers run as programs write their snapshots into, how often each server writes one and how many it keeps",
        EffectClass.OfflineOnly, (_, _, _) => Task.FromResult(set!.Show()))
    {
        Needs = [Need.OnServer(OperationRoles.Viewer)],
        Text = Words,
    };

    public Operation<BackupSetSetInput, BackupSetShown> Set => new("backup-set", "set",
        "Stores the suite's backup set (backup.yml) and sends it to every Gateway, Runner and Workspace: the folder servers run as programs write into (an absolute path), how often each server writes a snapshot and how many it keeps; a relative folder, an interval of zero or a keep below 1 is refused",
        EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var wanted = new BackupSet(string.IsNullOrWhiteSpace(input.Directory) ? null : input.Directory.Trim(),
                input.EveryHours is { } hours ? (hours > 0 && !double.IsInfinity(hours) ? TimeSpan.FromHours(hours) : throw new OperationFailedException($"every_hours is {hours.ToString(CultureInfo.InvariantCulture)}; write a number of hours above zero.") { Code = "set" }) : BackupSet.Defaults.Every,
                input.Keep ?? BackupSet.Defaults.Keep);
            if (wanted.Keep < 1) throw new OperationFailedException($"keep is {wanted.Keep.ToString(CultureInfo.InvariantCulture)}; write a whole number of at least 1.") { Code = "set" };
            try { set!.Save(wanted, ConsoleConfigRepository.Current ?? new ConfigActor(caller.Person, caller.Person)); }
            catch (BackupSetException ex) { throw new OperationFailedException(ex.Message, ex) { Code = "set" }; }
            return Task.FromResult(set.Show());
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        Text = Words,
    };

    /// <summary>Every operation of the backup set, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [Show, Set];

    private static string Words(BackupSetShown shown) =>
        $"{ConsoleBackupSet.Describe(new BackupSet(shown.Directory, TimeSpan.FromHours(shown.EveryHours), shown.Keep))}; under the host service each machine keeps its part in {shown.HostFolder}"
        + (shown.Problem is { } problem ? $"\n{problem}" : "");
}

/// <summary>
/// The backup set for the Restore page: <c>GET /api/backup-set</c> and <c>PUT /api/backup-set</c> (<c>{"directory", "every_hours", "keep"}</c>), each
/// running one of <see cref="ConsoleBackupSetOperations"/> as the signed-in person.
/// Design: docs/backup-and-recovery.md#the-backup-set
/// </summary>
[ApiController]
[Route("api/backup-set")]
[Authorize(Policies.Viewer)]
public sealed class BackupSetController(ConsoleBackupSetOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : new ContentResult { Content = JsonSerializer.Serialize(result.Value, OperationJson.Options), ContentType = "application/json", StatusCode = 200 };
    }

    /// <summary>The set and whether its file reads.</summary>
    [HttpGet]
    public Task<IActionResult> Show(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), ct);

    /// <summary>Saves the set and commits <c>backup.yml</c> and its copies in the signed-in person's name.</summary>
    [HttpPut]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Set([FromBody] JsonObject body, CancellationToken ct) =>
        RunAsync(operations.Set, new JsonObject { ["directory"] = body["directory"]?.DeepClone(), ["every_hours"] = body["every_hours"]?.DeepClone(), ["keep"] = body["keep"]?.DeepClone() }, ct);
}

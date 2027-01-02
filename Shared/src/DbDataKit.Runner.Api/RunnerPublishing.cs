using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Dialect;
using DbDataKit.Runner;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Runner.Staging;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Runner.Api;

/// <summary>A publishing call that is refused or fails, with the HTTP status the API answers it with (400 invalid, 403 policy, 404 unknown, 409 stale, 413 too large).</summary>
public class RunnerPublishException(int status, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public int Status { get; } = status;

    /// <summary>The code a caller acts on (<see cref="RunnerRefusalCodes"/>), answered in the body; null for a refusal that is only words.</summary>
    public string? Code { get; init; }
}

/// <summary>A binding that needs the administrator's confirmed choice (plan 27a IX17): a non-production channel of a slot uses the connection production uses. The scope is <c>bindings/runner/&lt;package&gt;/&lt;slot&gt;/&lt;channel&gt;</c>.</summary>
public sealed record RunnerUnconfirmedBinding(string Scope, string Slot, string Release, string Connection, string Effect);

/// <summary>A bind refused (409) until the choices it makes are confirmed; the answer names each one (<see cref="Needs"/>) and how to confirm it.</summary>
public sealed class RunnerPostureConfirmationException(IReadOnlyList<RunnerUnconfirmedBinding> needs)
    : RunnerPublishException(409, "Production's connection would serve a non-production channel: " + string.Join(" ", needs.Select(n => $"the slot '{n.Slot}' in '{n.Release}' would use '{n.Connection}'.")) + " Confirm each choice (the body's confirm list names the scopes) to record it.")
{
    public IReadOnlyList<RunnerUnconfirmedBinding> Needs { get; } = needs;
}

/// <summary>One file of a version as the publisher lists it: path inside the package, SHA-256 in hexadecimal, size and media type.</summary>
public sealed record PublishFile(string Path, string Sha256, long Size, string? MediaType);

/// <summary>A publish: the manifest text (package/1 YAML) and files of the next version of the <c>integration</c> <paramref name="Name"/>.</summary>
/// <param name="Mode">Null takes the kind's default (<c>serve</c> until staging activates by itself, R17).</param>
/// <param name="ExpectedVersion">The highest version number the package has, as the publisher saw it (0 for a first publish); null does not check.</param>
/// <param name="Format">The format of the manifest (24a UC01): the body's <c>format</c>; null takes the manifest's own <c>schemaVersion</c>, or 1. A format this runner does not read is refused naming both numbers.</param>
public sealed record PublishInput(string Name, string Manifest, IReadOnlyList<PublishFile> Files, string Channel, PublishMode? Mode = null, IReadOnlyList<string>? DependsOn = null,
    int? ExpectedVersion = null, string? Note = null, string? Signature = null, int? Format = null);

/// <summary>What a publish did. <see cref="Signature"/> is what the signature check found (<c>unsigned</c> until the verifier of plan 30 section 6.2 exists).</summary>
public sealed record PublishOutcome(string Package, string Channel, int Version, bool Changed, PublishMode Mode, string Signature, IReadOnlyList<string> Tasks);

/// <summary>
/// What an administrator says to an activation, a switch or a rollback: the losses confirmed (with the list echoed), the choice to activate although instances failed, and that the move goes ahead although it removes or retypes a column
/// another definition reads (<see cref="ConfirmCompatibility"/>, kept in the move's note and the audit).
/// </summary>
public sealed record ActivateOptions(bool ConfirmLosses = false, IReadOnlyList<string>? Losses = null, bool Anyway = false, string? Reason = null, bool ConfirmCompatibility = false);

/// <summary>What an upload did: the file's hash and size, and whether the runner had it already (nothing was read then).</summary>
public sealed record ArtifactStored(string Sha256, long Size, bool Already);

/// <summary>
/// Plan 30's publishing for the <c>integration</c> kind on a runner (plan 28a R16), as a service layer the management API and the development command <c>package install</c> both call, so both take the same path: artifacts
/// streamed into the payload store by hash and checked, the publish validated by the kind's validator, the life cycle with <c>expected_version</c>, bindings, the task projection rebuilt for the package and channel whenever
/// what a channel serves changes (so the scheduler picks the new version up, or drops a retired one), and every change (and every refusal) in the audit with who, kind, name, version, channel and outcome, never file content.
/// </summary>
public sealed partial class RunnerPublishing
{
    public const string Kind = RunnerPackages.Kind;
    public const string PublishVerb = "runner.package.publish";
    public const string InstallVerb = "runner.package.install";
    public const string UploadVerb = "runner.artifact.upload";
    public const string ActivateVerb = "runner.package.activate";
    public const string SwitchVerb = "runner.package.switch";
    public const string RollbackVerb = "runner.package.rollback";
    public const string RetireVerb = "runner.package.retire";
    public const string PruneVerb = "runner.package.prune";
    public const string BindVerb = "runner.package.bind";
    public const string SettingVerb = "runner.setting.set";

    /// <summary>The owner of uploaded files in the payload store.</summary>
    public const string PayloadOwner = "runner";

    public const string RequireSignaturesSetting = "require_signatures";

    /// <summary>The administrator's requirement that a version reaches production only after a trial run (plan 27a IX16).</summary>
    public const string RequireTrialRunSetting = "require_trial_run";

    /// <summary>The default size cap of one uploaded file: 512 MiB.</summary>
    public const long DefaultMaxArtifactBytes = 512L * 1024 * 1024;

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Rule();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_.-]{0,63}$")]
    private static partial Regex SlotRule();

    private readonly StateDatabase _state;
    private readonly PayloadStore _payloads;
    private readonly DefinitionStore _store;
    private readonly TaskProjections _projections;
    private readonly AuditLog _audit;
    private readonly DbDataKit.Web.Trust.GroupSettings _settings;
    private readonly IVersionSignatureVerifier _verifier;
    private readonly RunnerInstances _instances;
    private readonly TimeSpan _lease;

    /// <param name="instanceLease">How long an instance may be silent before it is not live to the group (what activation counts as "every live instance").</param>
    /// <param name="activation">How an activation waits for runs in flight; the defaults when null.</param>
    public RunnerPublishing(StateDatabase state, long maxArtifactBytes = DefaultMaxArtifactBytes, IVersionSignatureVerifier? verifier = null, TimeSpan? instanceLease = null, ActivationOptions? activation = null, string serviceId = RunnerNames.ServiceId,
        DbDataKit.State.Api.IPublisherKeys? publishers = null)
    {
        _lease = instanceLease ?? TimeSpan.FromSeconds(90);
        _instances = new RunnerInstances(state);
        _state = state;
        MaxArtifactBytes = maxArtifactBytes;
        Publishers = publishers ?? DbDataKit.State.Api.FixedPublisherKeys.None;
        _verifier = verifier ?? new DbDataKit.State.Api.PolicyKeyVerifier(Publishers);
        _payloads = new PayloadStore(state);
        _store = new DefinitionStore(state);
        Publisher = new DefinitionPublisher(state, RunnerPackages.Kinds(), _payloads, "runner") { ReleaseChannels = () => ReleaseChannels() };
        Activator = new PackageActivator(state, Publisher, activation);
        _projections = new TaskProjections(state);
        _audit = new AuditLog(state, serviceId);
        _settings = new DbDataKit.Web.Trust.GroupSettings(state);
    }

    public DefinitionPublisher Publisher { get; }

    /// <summary>The publisher keys the suite's policy names: what a signed version is checked against whenever it comes, and what every version needs when <c>require_signatures</c> is on; none for a command line on the state alone.</summary>
    public DbDataKit.State.Api.IPublisherKeys Publishers { get; }

    private DbDataKit.State.Api.DefinitionsApi? _api;

    /// <summary>
    /// The shared publish API (plan 30 PB02) on this runner's state, with the <c>integration</c> kind's rules as its hook (<see cref="IntegrationKindHook"/>): the routes of <see cref="RunnerPublishApi"/> hand their calls to it.
    /// Its audit is the runner's (<c>runner.package.*</c>), its owner rules are <see cref="OwnerScope"/>'s, its upload cap and payload owner are this runner's.
    /// </summary>
    public DbDataKit.State.Api.DefinitionsApi Api => _api ??= new DbDataKit.State.Api.DefinitionsApi(Publisher, _store, RunnerPackages.Kinds(), _payloads, _settings, "runner", AuditShared, null, MaxArtifactBytes, _verifier, null, Publishers,
        [new IntegrationKindHook(this), new AgentKindHook(this, DbDataKit.Agents.AgentDefinitions.Agent), new AgentKindHook(this, DbDataKit.Agents.AgentDefinitions.Skill)], PayloadOwner);

    /// <summary>
    /// A host's rule about the channels it serves (the console's embedded runner serves no production channel until an administrator chose it): says why a channel is refused, or null. Asked by every publish, activate, switch and
    /// rollback, which are refused with 403 and the message when it answers.
    /// </summary>
    public Func<string, string?>? ChannelRefusal { get; init; }

    internal void RequireChannelServed(string channel)
    {
        if (ChannelRefusal?.Invoke(channel) is { } refusal) throw new RunnerPublishException(403, refusal);
    }

    /// <summary>Activation, switch and rollback with the progress migration (plan 28a R18).</summary>
    public PackageActivator Activator { get; }

    /// <summary>The ids of the instances that are live now (inside their lease): what "every instance is ready" is counted over.</summary>
    public IReadOnlyList<string> LiveInstanceIds() => [.. _instances.LiveInstances(_lease).Select(i => i.Instance.Id.ToString("D"))];

    /// <summary>The size cap of one uploaded file, in bytes.</summary>
    public long MaxArtifactBytes { get; }

    // ---- settings

    /// <summary>
    /// The group's settings file in its copy of the console's configuration (<c>runner.yaml</c>, <see cref="RunnerGroupConfig"/>), which keeps
    /// <c>require_signatures</c> and <c>require_trial_run</c>. Null for a runner that keeps no copy: both read false, and a change is refused.
    /// </summary>
    public DbDataKit.Web.Trust.GroupConfigFile? Config { get; init; }

    /// <summary>
    /// The install's channels list as it is now (<c>lifecycles/default.yaml</c> of the runner's copy of its configuration folder): which channels are production for
    /// the trial run and the production-connection check, which production channel each other channel reads from, and the channels a group may serve.
    /// </summary>
    public Func<ReleaseChannelList> ReleaseChannels { get; init; } = () => ReleaseChannelList.Default;

    private DbDataKit.Web.Trust.GroupConfigFile ConfigToChange() =>
        Config ?? throw new RunnerPublishException(409, $"This runner keeps no copy of the console's configuration, where its settings are kept ({RunnerGroupConfig.FileName}).");

    /// <summary>The administrator's setting: refuse a version that is not signed. Shared by the group (kept in <c>runner.yaml</c> of its copy of the console's configuration).</summary>
    public bool RequireSignatures => Config?.Flag(RequireSignaturesSetting) ?? false;

    public void SetRequireSignatures(bool value, RunnerActor actor)
    {
        ConfigToChange().SetFlag(RequireSignaturesSetting, value, value ? "Require signed versions" : "Stop requiring signed versions", RunnerGroupConfig.AuthorOf(actor));
        Record(SettingVerb, actor, "setting", RequireSignaturesSetting, AuditEvent.Ok, new { value });
    }

    /// <summary>
    /// The administrator's requirement (plan 27a IX16): a version is promoted to production (<c>activate</c> or <c>switch</c> on a production channel of the install's channels list) only after it has had a <b>trial run</b>, a run that succeeded in a channel other than production, where its connection
    /// slots are bound to the channel's own connections. Shared by the group, kept in <c>runner.yaml</c> of its copy of the console's configuration, recorded with who and when in the audit. A <b>dry run</b> does not count: it changes nothing and proves only that the reads work.
    /// </summary>
    public bool RequireTrialRun => Config?.Flag(RequireTrialRunSetting) ?? false;

    public void SetRequireTrialRun(bool value, RunnerActor actor)
    {
        ConfigToChange().SetFlag(RequireTrialRunSetting, value, value ? "Require a trial run before production" : "Stop requiring a trial run before production", RunnerGroupConfig.AuthorOf(actor));
        Record(SettingVerb, actor, "setting", RequireTrialRunSetting, AuditEvent.Ok, new { value });
    }

    /// <summary>The setting of the channels the group serves, the list <c>channels</c> of <c>runner.yaml</c>.</summary>
    public const string ChannelsSetting = RunnerGroupConfig.ChannelsKey;

    /// <summary>
    /// The channels the group's <c>runner.yaml</c> names, or every channel of the install's channels list when it names none. Each instance reads the
    /// list at its start, so a change applies at each instance's next start.
    /// </summary>
    public IReadOnlyList<string> GroupChannels => Config is { } config ? RunnerGroupConfig.Channels(config, ReleaseChannels()) : ReleaseChannels().Names;

    /// <summary>Sets the group's channels in <c>runner.yaml</c>, recorded in the name of <paramref name="actor"/>; a name that is no channel name, a name given twice, or no name is refused with 400.</summary>
    public void SetChannels(IReadOnlyList<string> channels, RunnerActor actor)
    {
        ArgumentNullException.ThrowIfNull(channels);
        if (channels.Count == 0) throw new RunnerPublishException(400, "Name at least one channel.");
        if (channels.FirstOrDefault(c => !ReleaseChannelNames.IsChannelName(c)) is { } bad)
            throw new RunnerPublishException(400, ReleaseChannelNames.ChannelNameProblem(bad)!);
        if (channels.GroupBy(c => c, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new RunnerPublishException(400, $"'{twice.Key}' is named twice.");
        var list = ReleaseChannels();
        if (channels.Select(c => list.NotOnList(c, "The group's channels")).FirstOrDefault(p => p is not null) is { } notOnList)
            throw new RunnerPublishException(400, notOnList);
        ConfigToChange().SetList(ChannelsSetting, channels, $"Serve the channels {string.Join(", ", channels)}", RunnerGroupConfig.AuthorOf(actor));
        Record(SettingVerb, actor, "setting", ChannelsSetting, AuditEvent.Ok, new { value = channels });
    }

    /// <summary>The setting of the tasks' limits, the section <c>limits</c> of <c>runner.yaml</c>.</summary>
    public const string LimitsSetting = RunnerGroupConfig.LimitsKey;

    /// <summary>The group's limits of its tasks (<see cref="Execution.GroupLimits"/>): <see cref="Execution.GroupLimits.None"/> for a runner that keeps no copy.</summary>
    public Execution.GroupLimits GroupLimits => Config is { } config ? RunnerGroupConfig.Limits(config) : Execution.GroupLimits.None;

    /// <summary>Sets the group's limits in <c>runner.yaml</c>, recorded in the name of <paramref name="actor"/>; limits the file would refuse are refused with 400, naming the setting.</summary>
    public void SetLimits(Execution.GroupLimits limits, RunnerActor actor)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var leaves = RunnerGroupConfig.LeavesOf(limits);
        try { RunnerGroupConfig.Limits(leaves, "the limits"); }
        catch (DbDataKit.Web.Trust.GroupConfigException ex) { throw new RunnerPublishException(400, ex.Message, ex); }
        ConfigToChange().SetMapping(LimitsSetting, leaves, "Change the tasks' limits", RunnerGroupConfig.AuthorOf(actor));
        Record(SettingVerb, actor, "setting", LimitsSetting, AuditEvent.Ok, new { value = leaves });
    }

    /// <summary>
    /// True when the version has a trial run: a run of the package at that version that succeeded in a channel other than production and was not a dry run. Looked up in the run history, so there is nothing else to keep (and a version whose runs the
    /// retention removed needs a new one).
    /// </summary>
    public bool HasTrialRun(string name, int version)
    {
        var runs = new RunStore(_state, RunnerNames.EngineService);
        var text = version.ToString(CultureInfo.InvariantCulture);
        var channels = ReleaseChannels();
        foreach (var run in runs.Read(new RunQuery(RunnerNames.EngineService, Outcome: Monitoring.RunOutcome.Succeeded, Limit: 500, Package: name)))
        {
            if (run.PackageVersion != text || run.Channel is null || ReleaseChannelNames.IsProduction(channels, run.Channel)) continue;
            // only a dry run writes lines under this item
            if (runs.Logs(run.Id, null, 20).Any(l => l.Item == DbDataKit.Jobs.RunLogItems.DryRun)) continue;
            return true;
        }

        return false;
    }

    private void RequireTrialRunFor(string name, string channel, int version)
    {
        if (!RequireTrialRun || !ReleaseChannelNames.IsProduction(ReleaseChannels(), channel) || HasTrialRun(name, version)) return;
        throw new RunnerPublishException(409, $"Version {version} of '{name}' has had no trial run, and this runner requires one before a version reaches production: run its tasks in another channel (tasks run {name}/<channel>/<task>), where its connections are bound to the channel's own, and promote it when a run has succeeded (a dry run does not count). An administrator can turn the requirement off ({RequireTrialRunSetting}).");
    }

    // ---- ownership (OwnerScope: a publisher changes only the packages it created)

    private static string OwnerKey(string name) => $"owner/{Kind}/{name}";

    /// <summary>The id of the client that created the package, null for one an administrator made (or none yet).</summary>
    public string? Owner(string name) => _settings.Get(OwnerKey(name));

    /// <summary>Records <paramref name="clientId"/> as the owner of a new package; the first claim stands. True when it is the owner now.</summary>
    public bool ClaimOwner(string name, string clientId) => _settings.Put(OwnerKey(name), clientId) == clientId;

    public bool Exists(string name) => _store.Versions(Kind, name).Count > 0;

    // ---- artifacts

    private Guid? Find(string sha) => Publisher.FindArtifact(sha) ?? _payloads.FindComplete(sha, PayloadOwner);

    /// <summary>Whether a file with this hash is stored (by a version or by an upload not yet named by one).</summary>
    public bool HasArtifact(string sha256) => Sha256Rule().IsMatch(sha256.ToLowerInvariant()) && Find(sha256.ToLowerInvariant()) is not null;

    public static bool IsSha256(string text) => Sha256Rule().IsMatch(text.ToLowerInvariant());

    /// <summary>
    /// Streams <paramref name="body"/> into the payload store (one buffer and one chunk in memory, whatever the size), hashing as it goes. When the hash of what arrived is not <paramref name="sha256"/>, nothing is kept and the
    /// refusal names both hashes; a file past <see cref="MaxArtifactBytes"/> is refused with 413. A file the runner has already is not read.
    /// </summary>
    public async Task<ArtifactStored> StoreArtifactAsync(string sha256, Stream body, string? mediaType, RunnerActor actor, CancellationToken ct = default, bool audit = true)
    {
        var sha = sha256.ToLowerInvariant();
        if (!Sha256Rule().IsMatch(sha)) throw new RunnerPublishException(400, $"'{sha256}' is not a SHA-256: write 64 hexadecimal digits.");
        if (Find(sha) is { } existing) return new ArtifactStored(sha, _payloads.Get(existing)?.Size ?? 0, true);

        var writer = _payloads.OpenWrite(new PayloadOptions(mediaType, PayloadOwner, $"upload/{sha}", actor.Id, MaxBytes: MaxArtifactBytes, Label: $"the upload {sha}"));
        var id = writer.Id;
        string? actual = null;
        long size;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await writer.WriteAsync(buffer.AsMemory(0, read), ct);
            }

            size = writer.Length;
            actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            if (actual == sha) writer.Complete();
        }
        catch (PayloadTooLargeException ex)
        {
            await writer.DisposeAsync();
            _payloads.Delete(id);
            var message = $"The file named {sha} is larger than the cap of {MaxArtifactBytes} bytes.";
            Record(UploadVerb, actor, "artifact", sha, AuditEvent.Refused, new { reason = "too large", max_bytes = MaxArtifactBytes });
            throw new RunnerPublishException(413, message, ex);
        }
        catch
        {
            await writer.DisposeAsync();
            _payloads.Delete(id);
            throw;
        }

        await writer.DisposeAsync();
        if (actual != sha)
        {
            _payloads.Delete(id);
            var message = $"The bytes received hash to {actual}, not to {sha}, the hash the upload names; nothing was stored.";
            Record(UploadVerb, actor, "artifact", sha, AuditEvent.Refused, new { reason = "hash mismatch", sha256_named = sha, sha256_received = actual, size });
            throw new RunnerPublishException(400, message);
        }

        if (audit) Record(UploadVerb, actor, "artifact", sha, AuditEvent.Ok, new { size });
        return new ArtifactStored(sha, size, false);
    }

    // ---- publish

    /// <summary>
    /// What a publish of <paramref name="manifest"/> checks before anything is stored: the names, the channel this host serves, and that the package's triggers make no loop across the channel's packages (plan 28a R13). A built-in package's
    /// name is the runner's own (<see cref="BuiltInPackageNames"/>): only the runner's install of it (<paramref name="builtIn"/>) publishes under it, so no publisher can stand in for a built-in package. Throws <see cref="RunnerPublishException"/>.
    /// </summary>
    internal void CheckPublish(string name, string channel, string manifest, bool builtIn = false)
    {
        if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name: use 1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit.");
        if (!builtIn && BuiltInPackageNames.Contains(name))
            throw new RunnerPublishException(403, $"'{name}' is the name of a package this runner ships with its program and installs itself, so nothing else is published under it. Publish the package under another name.");
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
        RequireChannelServed(channel);
        if (PackageManifestReader.Load(manifest, $"{Kind}/{name}") is { Ok: true, Manifest: { } candidate })
        {
            var deployment = TaskDeployments.FindKeyOfChannel(_state, channel);
            try { ProjectionDocuments.RequireNoCycle(_projections.ListByDeployment(deployment), name, deployment, ProjectionDocuments.RowsOf(candidate, "0"), channel); }
            catch (TriggerCycleException ex) { throw new RunnerPublishException(400, ex.Message, ex); }
        }
    }

    /// <summary>Validates and stores the next version of an <c>integration</c> and serves or stages it. A served version replaces the channel's task projection; a staged one is not run until it is activated.</summary>
    public PublishOutcome Publish(PublishInput input, RunnerActor actor, string verb = PublishVerb)
    {
        var target = $"{input.Name}/{input.Channel}";
        try
        {
            CheckPublish(input.Name, input.Channel, input.Manifest, builtIn: actor == BuiltInInstaller.Actor);
            var refs = new List<ArtifactRef>();
            foreach (var file in input.Files)
            {
                var sha = file.Sha256.ToLowerInvariant();
                refs.Add(new ArtifactRef(file.Path, sha, file.Size, file.MediaType, Sha256Rule().IsMatch(sha) ? Find(sha) : null));
            }

            // the signature (plan 30 section 6.2) is not verified in this slice: the default verifier records 'unsigned', and a group that requires signatures refuses what it cannot verify
            var verdict = _verifier.Verify(new VersionSignatureRequest(Kind, input.Name, input.Manifest, refs, input.Signature));
            if (RequireSignatures && verdict.State != SignatureState.Verified) throw new RunnerPublishException(403, UnsignedMessage(input.Name, verdict) + ".");

            PublishResult result;
            try
            {
                result = Publisher.Publish(new PublishRequest(Kind, input.Name, input.Manifest, actor.Id, input.Channel, input.Mode, input.DependsOn, input.Note, refs, ExpectedVersion: input.ExpectedVersion, Format: input.Format));
            }
            catch (Exception ex) when (Translate(ex) is { } translated) { throw translated; }

            if (result.Mode == PublishMode.Serve) RebuildProjection(input.Name, input.Channel);
            var tasks = TasksOf(input.Manifest);
            Record(verb, actor, "package", target, AuditEvent.Ok,
                new { kind = Kind, name = input.Name, version = result.Version.Version, channel = input.Channel, mode = result.Mode.ToString().ToLowerInvariant(), changed = result.Changed, files = refs.Count, signature = verdict.Word });
            return new PublishOutcome(input.Name, input.Channel, result.Version.Version, result.Changed, result.Mode, verdict.Word, tasks);
        }
        catch (RunnerPublishException ex)
        {
            Record(verb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name = input.Name, channel = input.Channel, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    /// <summary>The refusal of an unsigned version where <c>require_signatures</c> is on, without its closing full stop.</summary>
    internal static string UnsignedMessage(string name, SignatureVerdict verdict, string kind = Kind) =>
        $"This runner requires signed versions (require_signatures is on) and the {kind} '{name}' has no valid signature: the signature of its manifest, which lists every file's path and SHA-256, is missing"
        + (verdict.Message is null ? "" : $" ({verdict.Message})") + $". Publish it signed with a key an administrator trusts for {kind}, or have an administrator turn require_signatures off";

    // ---- life cycle

    /// <summary>
    /// Makes the staged version the channel's active one, as an administrator's act: when every live instance is ready (or <see cref="ActivateOptions.Anyway"/>, a recorded choice: the instances that failed keep the previous version and say so),
    /// and, when the dry run listed losses, only with <see cref="ActivateOptions.ConfirmLosses"/> and the list echoed. It waits for the runs in flight, migrates the progress and rebuilds the projection in one transaction. The returned outcome says
    /// when it is still waiting for runs.
    /// </summary>
    public Task<ActivationOutcome> ActivateAsync(string name, string channel, int? expectedVersion, RunnerActor actor, ActivateOptions? options = null, CancellationToken ct = default) =>
        ActAsync(ActivateVerb, name, channel, actor, async () =>
        {
            options ??= new ActivateOptions();
            var preview = Activator.Preview(name, channel) ?? throw new RunnerPublishException(404, $"The integration '{name}' has nothing staged in channel '{channel}'.");
            var confirmed = false;
            if (preview.Losses.Count > 0)
            {
                if (!options.ConfirmLosses)
                    throw new RunnerPublishException(409, $"Version {preview.Version} of '{name}' loses progress: {string.Join("; ", preview.Losses)}. To activate it anyway, send confirm_losses: true with the same list in losses.");
                if (options.Losses is null || !preview.Losses.OrderBy(l => l, StringComparer.Ordinal).SequenceEqual(options.Losses.OrderBy(l => l, StringComparer.Ordinal), StringComparer.Ordinal))
                    throw new RunnerPublishException(409, $"The losses you confirmed are not the ones version {preview.Version} of '{name}' has now. It loses: {string.Join("; ", preview.Losses)}. Send them in losses with confirm_losses: true.");
                confirmed = true;
            }

            RequireTrialRunFor(name, channel, preview.Version);
            var compatible = Compatible(name, channel, $"Activating version {preview.Version} of '{name}' in '{channel}'", CompatibilityOf(name, channel, preview.Version), options.ConfirmCompatibility, actor);
            var outcome = await Activator.ActivateAsync(name, channel, new ActivationRequest(options.Anyway ? ActivationMode.Anyway : ActivationMode.Administrator, actor.Id, LiveInstanceIds(), confirmed, Words(options.Reason, compatible), expectedVersion), ct).ConfigureAwait(false);
            return Settled(name, outcome, anywayHint: !options.Anyway);
        }, o => new { version = o.Version, state = o.State.ToString(), anyway = options?.Anyway ?? false, confirmed_losses = o.Losses.ToArray(), busy_tasks = o.BusyTasks.ToArray() }, rebuild: false);

    /// <summary>Points the channel at any stored version (promotion), migrating the progress of every task (a migration that loses progress needs <see cref="ActivateOptions.ConfirmLosses"/> and the list echoed).</summary>
    public Task<ActivationOutcome> SwitchAsync(string name, string channel, int version, int? expectedVersion, RunnerActor actor, ActivateOptions? options = null, CancellationToken ct = default) =>
        ActAsync(SwitchVerb, name, channel, actor, async () =>
        {
            options ??= new ActivateOptions();
            RequireTrialRunFor(name, channel, version);
            var compatible = Publisher.Head(Kind, name, channel)?.Active == version ? null
                : Compatible(name, channel, $"Switching '{name}' in '{channel}' to version {version}", CompatibilityOf(name, channel, version), options.ConfirmCompatibility, actor);
            var outcome = await Activator.SwitchAsync(name, channel, version, new ActivationRequest(ActivationMode.Administrator, actor.Id, LiveInstanceIds(), options.ConfirmLosses, Words(options.Reason, compatible), expectedVersion), ct).ConfigureAwait(false);
            return Settled(name, outcome, anywayHint: false);
        }, o => new { version = o.Version, state = o.State.ToString(), confirmed_losses = o.Losses.ToArray(), busy_tasks = o.BusyTasks.ToArray() }, rebuild: false);

    /// <summary>Returns the channel to its previous version; the progress the version being left migrated is put back from its history, in one transaction with the pointer and the projection.</summary>
    public Task<ActivationOutcome> RollbackAsync(string name, string channel, int? expectedVersion, RunnerActor actor, ActivateOptions? options = null, CancellationToken ct = default) =>
        ActAsync(RollbackVerb, name, channel, actor, async () =>
        {
            options ??= new ActivateOptions();
            var compatible = Publisher.Head(Kind, name, channel)?.Previous is { } back
                ? Compatible(name, channel, $"Rolling '{name}' in '{channel}' back to version {back}", CompatibilityOf(name, channel, back), options.ConfirmCompatibility, actor)
                : null;
            var outcome = await Activator.RollbackAsync(name, channel, new ActivationRequest(ActivationMode.Administrator, actor.Id, LiveInstanceIds(), options.ConfirmLosses, Words(options.Reason, compatible), expectedVersion), ct).ConfigureAwait(false);
            return Settled(name, outcome, anywayHint: false);
        }, o => new { version = o.Version, state = o.State.ToString(), confirmed_losses = o.Losses.ToArray(), busy_tasks = o.BusyTasks.ToArray() }, rebuild: false);

    // the words a move keeps in its note: the administrator's reason, then the compatibility warning they confirmed
    private static string? Words(string? reason, string? compatible) =>
        string.Join("; ", new[] { string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(), compatible }.Where(w => w is not null)) is { Length: > 0 } words ? words : null;

    /// <summary>What an activation that did not happen means to the caller: a refusal with its status, or (still waiting for runs) an outcome to show.</summary>
    private static ActivationOutcome Settled(string name, ActivationOutcome outcome, bool anywayHint) => outcome.State switch
    {
        ActivationState.Activated or ActivationState.WaitingForRuns => outcome,
        ActivationState.NothingStaged => throw new RunnerPublishException(404, outcome.Message),
        ActivationState.NotReady => throw new RunnerPublishException(409, outcome.Message + (anywayHint ? " An administrator can activate it anyway (anyway: true): the instances that failed keep the previous version and say so, and the choice is recorded." : ""))
            { Code = RunnerRefusalCodes.NotReadyEverywhere },
        ActivationState.AlreadyDone => throw new RunnerPublishException(409, outcome.Message),
        _ => throw new RunnerPublishException(409, outcome.Message),
    };

    private async Task<T> ActAsync<T>(string verb, string name, string channel, RunnerActor actor, Func<Task<T>> work, Func<T, object> detail, bool rebuild)
    {
        var target = $"{name}/{channel}";
        try
        {
            if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
            if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
            RequireChannelServed(channel);
            T result;
            try { result = await work().ConfigureAwait(false); }
            catch (ProgressMigrationException ex) { throw new RunnerPublishException(400, ex.Message, ex); }
            catch (Exception ex) when (Translate(ex) is { } translated) { throw translated; }
            if (rebuild) RebuildProjection(name, channel);
            Record(verb, actor, "package", target, AuditEvent.Ok, Merge(new { kind = Kind, name, channel }, detail(result)));
            return result;
        }
        catch (RunnerPublishException ex)
        {
            Record(verb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name, channel, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    /// <summary>
    /// Removes versions of the package an administrator no longer wants, or says what it would remove (<paramref name="dryRun"/>; plan 30 PB05): <paramref name="keep"/> the newest N, or the named <paramref name="versions"/>. Never the version a channel
    /// serves, has staged or served before, nor one another version pins; a file goes when no kept version names it. Only a real prune is audited.
    /// </summary>
    public PrunePlan Prune(string name, int? keep, IReadOnlyList<int>? versions, bool dryRun, RunnerActor actor)
    {
        if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
        try
        {
            var plan = Publisher.Prune(Kind, name, actor.Id, keep, versions, dryRun);
            if (!dryRun) Record(PruneVerb, actor, "package", name, AuditEvent.Ok, new { kind = Kind, name, removed = plan.Remove, files = plan.Artifacts.Count });
            return plan;
        }
        catch (ArgumentException ex) { throw new RunnerPublishException(400, ex.Message, ex); }
        catch (DefinitionNotFoundException ex) { throw new RunnerPublishException(404, ex.Message, ex); }
    }

    /// <summary>Stops serving the package in the channel and drops its schedule there; the versions stay. False when the channel had nothing.</summary>
    public bool Retire(string name, string channel, int? expectedVersion, RunnerActor actor) =>
        Act(RetireVerb, name, channel, actor, () => Publisher.Retire(Kind, name, actor.Id, channel, expectedVersion), retired => new { retired });

    private T Act<T>(string verb, string name, string channel, RunnerActor actor, Func<T> work, Func<T, object> detail)
    {
        var target = $"{name}/{channel}";
        try
        {
            if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
            if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
            T result;
            try { result = work(); }
            catch (Exception ex) when (Translate(ex) is { } translated) { throw translated; }
            RebuildProjection(name, channel);
            Record(verb, actor, "package", target, AuditEvent.Ok, Merge(new { kind = Kind, name, channel }, detail(result)));
            return result;
        }
        catch (RunnerPublishException ex)
        {
            Record(verb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name, channel, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    private static JsonObject Merge(object first, object second)
    {
        var result = JsonSerializer.SerializeToNode(first)!.AsObject();
        foreach (var (key, value) in JsonSerializer.SerializeToNode(second)!.AsObject()) result[key] = value?.DeepClone();
        return result;
    }

    private static RunnerPublishException? Translate(Exception ex) => ex switch
    {
        DefinitionConflictException => new RunnerPublishException(409, ex.Message),
        DefinitionNotFoundException => new RunnerPublishException(404, ex.Message),
        DefinitionRejectedException => new RunnerPublishException(400, ex.Message),
        ArgumentException => new RunnerPublishException(400, ex.Message),
        _ => null,
    };

    /// <summary>
    /// Replaces the channel's task projection with the tasks of the version the channel serves now (what the scheduler reads), or removes it when the channel serves nothing. It reads the head again, so whichever
    /// change comes last leaves the projection of what is served.
    /// </summary>
    public void RebuildProjection(string name, string channel)
    {
        IReadOnlyList<TaskProjectionRow> rows = [];
        if (Publisher.Head(Kind, name, channel)?.Active is { } active && _store.Get(Kind, name, active) is { } version)
        {
            var manifest = PackageManifestReader.Load(version.Content, $"{Kind}/{name}@{active}").ThrowIfInvalid();
            rows = ProjectionDocuments.RowsOf(manifest, active.ToString(CultureInfo.InvariantCulture));
        }

        _projections.Replace(name, TaskDeployments.KeyOfChannel(_state, channel), rows);
    }

    internal static IReadOnlyList<string> TasksOf(string manifestText) =>
        PackageManifestReader.Load(manifestText, "manifest") is { Ok: true, Manifest: { } m } ? [.. m.Tasks.Select(t => t.Name)] : [];

    // ---- bindings

    /// <summary>Fills slots for a channel (slot name to what it is bound to). The package need not exist yet: a version that declares a slot is refused in a channel where the slot is unbound (plan 30), so the slots of a package's first version are bound before it is published (plan 28c E07). Names, never values, are audited.</summary>
    public IReadOnlyList<DefinitionBinding> Bind(string name, string channel, IReadOnlyDictionary<string, string> slots, int? expectedRevision, RunnerActor actor, IReadOnlyCollection<string>? confirm = null, string? note = null)
    {
        var target = $"{name}/{channel}";
        try
        {
            CheckBind(name, channel, slots, confirm);
            try
            {
                Publisher.BindSlots(channel, Kind, name, slots, ChangeBy(actor, $"Bind {name} {string.Join(", ", slots.Keys.Order(StringComparer.Ordinal))} in {channel}"), expectedRevision);
            }
            catch (Exception ex) when (Translate(ex) is { } translated) { throw translated; }

            ReconcilePosture(name, actor, note);

            Record(BindVerb, actor, "package", target, AuditEvent.Ok, new { kind = Kind, name, channel, slots = slots.Keys.Order(StringComparer.Ordinal).ToArray() });
            return Publisher.Bindings(channel, Kind, name);
        }
        catch (RunnerPublishException ex)
        {
            Record(BindVerb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name, channel, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    /// <summary>What a bind checks before it writes: the names, and (plan 27a IX17) that production's connection is not shared with a non-production channel unless confirmed. Throws <see cref="RunnerPublishException"/> or <see cref="RunnerPostureConfirmationException"/>.</summary>
    internal void CheckBind(string name, string channel, IReadOnlyDictionary<string, string> slots, IReadOnlyCollection<string>? confirm)
    {
        if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
        if (slots.Count == 0) throw new RunnerPublishException(400, "The body names no slot: {\"slots\": {\"<slot>\": \"<what it is bound to>\"}}.");
        foreach (var (slot, to) in slots)
        {
            if (!SlotRule().IsMatch(slot)) throw new RunnerPublishException(400, $"'{slot}' is not a slot name.");
            if (string.IsNullOrWhiteSpace(to)) throw new RunnerPublishException(400, $"The slot '{slot}' must be bound to something.");
        }

        var needs = UnconfirmedAfter(name, channel, slots).Where(u => !Confirmed(name, SlotOf(u), u.Release) && confirm?.Contains(u.Scope, StringComparer.Ordinal) != true).ToList();
        if (needs.Count > 0) throw new RunnerPostureConfirmationException(needs);
    }

    public const string UnbindVerb = "runner.package.unbind";

    /// <summary>
    /// Empties a slot's binding in a channel (plan 27a IX23). Refused (409) while the version the channel serves or has staged declares the slot, since its tasks could not run; otherwise removed, audited by names, and the
    /// posture choice the binding held is taken back. False when the slot was not bound.
    /// </summary>
    public bool Unbind(string name, string channel, string slot, RunnerActor actor)
    {
        var target = $"{name}/{channel}";
        try
        {
            CheckUnbind(name, channel, slot);
            var removed = Publisher.Unbind(channel, Kind, name, slot, ChangeBy(actor, $"Unbind {name} {slot} in {channel}"));
            if (removed)
            {
                Record(UnbindVerb, actor, "package", target, AuditEvent.Ok, new { kind = Kind, name, channel, slot });
                ReconcilePosture(name, actor, null);
            }

            return removed;
        }
        catch (RunnerPublishException ex)
        {
            Record(UnbindVerb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name, channel, slot, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    /// <summary>What an unbind checks: the names, and that no version the channel serves or has staged declares the slot (its tasks could not run). Throws <see cref="RunnerPublishException"/>.</summary>
    internal void CheckUnbind(string name, string channel, string slot)
    {
        if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
        if (!SlotRule().IsMatch(slot)) throw new RunnerPublishException(400, $"'{slot}' is not a slot name.");
        if (Publisher.HeadsOf(Kind, name).FirstOrDefault(h => h.Channel == channel) is { } head)
            foreach (var version in new[] { head.Active, head.Staged }.OfType<int>().Distinct())
                if (_store.Get(Kind, name, version) is { } stored && PackageManifestReader.Load(stored.Content, $"{name}@{version}") is { Ok: true, Manifest: { } manifest } && manifest.Tasks.Any(t => t.Connections.Any(c => c.Name == slot)))
                    throw new RunnerPublishException(409, $"The slot '{slot}' is declared by version {version} of '{name}', which channel '{channel}' serves or has staged: bind it to another connection instead of emptying it, or retire that version first.");
    }

    /// <summary>The scope a refused bind names for one slot of a package in a channel, which the caller passes back in <c>confirm</c>.</summary>
    public static string PostureScope(string package, string slot, string channel) => DbDataKit.Runner.Connections.RunnerSlotResolver.ProductionBindingScope(package, slot, channel);

    /// <summary>The name and words a change of the group's bindings file is recorded under.</summary>
    public static BindingChange ChangeBy(RunnerActor actor, string message)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return new BindingChange(actor.Id, message, actor.Name, actor.ViaKind == "command", actor.ViaId);
    }

    /// <summary>True when the binding of <paramref name="slot"/> in <paramref name="channel"/> carries the confirmation that it uses production's connection.</summary>
    private bool Confirmed(string name, string slot, string channel) => Publisher.ChannelBindingsOf(channel, Kind, name).ProductionConfirmed.ContainsKey(slot);

    // the slot of a refusal's item, which names it package/slot
    private static string SlotOf(RunnerUnconfirmedBinding u) => u.Slot[(u.Slot.IndexOf('/', StringComparison.Ordinal) + 1)..];

    // each binding of a channel that is not production to a connection a production channel binds the same slot to
    private IEnumerable<RunnerUnconfirmedBinding> Unconfirmed(IReadOnlyList<DefinitionBinding> bindings)
    {
        var channels = ReleaseChannels();
        foreach (var bySlot in bindings.GroupBy(b => b.Slot, StringComparer.Ordinal))
        {
            var production = bySlot.Where(b => channels.IsProduction(b.Channel)).ToList();
            foreach (var other in bySlot.Where(b => !channels.IsProduction(b.Channel)))
            {
                if (production.FirstOrDefault(p => p.BoundTo == other.BoundTo) is not { } shared) continue;
                yield return new RunnerUnconfirmedBinding(PostureScope(other.Name, other.Slot, other.Channel), $"{other.Name}/{other.Slot}", other.Channel, shared.BoundTo,
                    $"The slot '{other.Name}/{other.Slot}' would use '{shared.BoundTo}', which the production channel '{shared.Channel}' uses, in the channel '{other.Channel}': what a task sends or writes there reaches production's far side. {PostureSetting.ProductionBindingOnNonProduction.Effect}");
            }
        }
    }

    private IReadOnlyList<RunnerUnconfirmedBinding> UnconfirmedAfter(string name, string channel, IReadOnlyDictionary<string, string> change)
    {
        var after = Publisher.BindingsOf(Kind, name).Where(b => !(b.Channel == channel && change.ContainsKey(b.Slot))).ToList();
        var now = DateTimeOffset.UtcNow;
        foreach (var (slot, to) in change) after.Add(new DefinitionBinding(channel, Kind, name, slot, to, 0, "", now));
        return [.. Unconfirmed(after)];
    }

    /// <summary>
    /// Writes the confirmation into each channel's binding that uses production's connection now (a bind that made one was refused unless an administrator confirmed it), and takes it out
    /// of the bindings that no longer share production's connection.
    /// </summary>
    internal void ReconcilePosture(string name, RunnerActor actor, string? note)
    {
        var needed = Unconfirmed(Publisher.BindingsOf(Kind, name)).ToList();
        var at = DateTimeOffset.UtcNow;
        foreach (var entry in Publisher.BindingStore.Read().Where(e => e.Kind == Kind && e.Name == name))
        {
            var want = needed.Where(n => n.Release == entry.Channel).Select(n => (Slot: SlotOf(n), n.Release, n.Connection)).ToList();
            if (want.Count == 0 && entry.ProductionConfirmed.Count == 0) continue;
            if (want.Count == entry.ProductionConfirmed.Count && want.All(w => entry.ProductionConfirmed.ContainsKey(w.Slot))) continue;
            Publisher.BindingStore.Change(Kind, name, entry.Channel, current =>
            {
                var grants = new Dictionary<string, BindingGrant>(StringComparer.Ordinal);
                foreach (var w in want)
                    grants[w.Slot] = current.ProductionConfirmed.TryGetValue(w.Slot, out var held) ? held : new BindingGrant(actor.Id, at, note ?? $"{name}/{w.Slot} ({w.Release}) uses {w.Connection}");
                return current with { ProductionConfirmed = grants };
            }, ChangeBy(actor, $"Confirm the production connections of {name} in {entry.Channel}"));
        }
    }

    // ---- running outside the sandbox

    public const string AllowUnsandboxedVerb = "runner.package.unsandboxed.allow";
    public const string RevokeUnsandboxedVerb = "runner.package.unsandboxed.revoke";

    /// <summary>Who allowed <paramref name="version"/> of the package to run outside the sandbox in <paramref name="channel"/>, or null.</summary>
    public BindingGrant? UnsandboxedGrant(string name, string channel, string version) =>
        Publisher.ChannelBindingsOf(channel, Kind, name).RunWithoutSandbox.GetValueOrDefault(version);

    /// <summary>
    /// Allows one version of a package to run outside the sandbox in one channel, written into that channel's binding of the package. Refused (409) unless <paramref name="confirmed"/>:
    /// the caller shows the effect and asks. Allowing it in one channel does not allow it in another, and a later version waits for its own allowance.
    /// </summary>
    public BindingGrant AllowUnsandboxed(string name, string channel, int version, string? note, bool confirmed, RunnerActor actor)
    {
        var target = $"{name}/{channel}";
        try
        {
            CheckUnsandboxed(name, channel, version);
            if (!confirmed)
                throw new RunnerPublishException(409, $"Version {version} of '{name}' in '{channel}' was not allowed, so nothing changed. {PostureSetting.Unsandboxed.Effect} Allow it again with confirm set to say that you accept this.");
            var key = version.ToString(CultureInfo.InvariantCulture);
            var grant = new BindingGrant(actor.Id, DateTimeOffset.UtcNow, note);
            Publisher.BindingStore.Change(Kind, name, channel, current =>
            {
                if (current.RunWithoutSandbox.ContainsKey(key)) return current;
                return current with { RunWithoutSandbox = new Dictionary<string, BindingGrant>(current.RunWithoutSandbox, StringComparer.Ordinal) { [key] = grant } };
            }, ChangeBy(actor, $"Allow {name} version {version} to run without the sandbox in {channel}"));
            var held = UnsandboxedGrant(name, channel, key)!;
            Record(AllowUnsandboxedVerb, actor, "package", target, AuditEvent.Ok, new { kind = Kind, name, channel, version, note });
            return held;
        }
        catch (RunnerPublishException ex)
        {
            Record(AllowUnsandboxedVerb, actor, "package", target, AuditEvent.Refused, new { kind = Kind, name, channel, version, status = ex.Status, reason = ex.Message });
            throw;
        }
    }

    /// <summary>Takes back the allowance of one version in one channel; false when there was none.</summary>
    public bool RevokeUnsandboxed(string name, string channel, int version, RunnerActor actor)
    {
        CheckUnsandboxed(name, channel, version);
        var key = version.ToString(CultureInfo.InvariantCulture);
        var removed = false;
        Publisher.BindingStore.Change(Kind, name, channel, current =>
        {
            if (!current.RunWithoutSandbox.ContainsKey(key)) return current;
            removed = true;
            var grants = new Dictionary<string, BindingGrant>(current.RunWithoutSandbox, StringComparer.Ordinal);
            grants.Remove(key);
            return current with { RunWithoutSandbox = grants };
        }, ChangeBy(actor, $"Stop allowing {name} version {version} to run without the sandbox in {channel}"));
        if (removed) Record(RevokeUnsandboxedVerb, actor, "package", $"{name}/{channel}", AuditEvent.Ok, new { kind = Kind, name, channel, version });
        return removed;
    }

    private static void CheckUnsandboxed(string name, string channel, int version)
    {
        if (!PackageManifestValidator.NameRule.IsMatch(name)) throw new RunnerPublishException(400, $"'{name}' is not a package name.");
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } notChannel) throw new RunnerPublishException(400, notChannel);
        if (version < 1) throw new RunnerPublishException(400, "version is the number of a version of the package, from 1.");
    }

    // ---- reading

    /// <summary>Every integration with what each channel serves.</summary>
    public JsonObject List()
    {
        var items = new JsonArray();
        foreach (var name in Publisher.Names(Kind))
            items.Add(new JsonObject
            {
                ["name"] = name,
                ["latest_version"] = _store.Versions(Kind, name).Max(v => v.Version),
                ["owner"] = Owner(name),
                ["channels"] = Channels(name),
                // the versions whose runs are refused until an administrator allows them unsandboxed, so the list says which wait
                ["waiting_versions"] = new JsonArray([.. _store.Versions(Kind, name).Select(v => v.Version).Order().Where(v => Isolation(name, v)?["runs_as"]?.GetValue<string>() == Waiting).Select(v => (JsonNode)JsonValue.Create(v))]),
            });
        return new JsonObject { ["kind"] = Kind, ["definitions"] = items };
    }

    private JsonArray Channels(string name) => new([.. Publisher.HeadsOf(Kind, name).Select(h => (JsonNode)new JsonObject { ["channel"] = h.Channel, ["active"] = h.Active, ["previous"] = h.Previous, ["staged"] = h.Staged })]);

    /// <summary>For each channel with a staged version: how far the instances are, the progress its activation would lose (what an administrator confirms) and the hold it waits behind.</summary>
    private JsonArray Staging(string name) => new([.. Publisher.HeadsOf(Kind, name).Where(h => h.Staged is not null).Select(h =>
    {
        var progress = Publisher.Status.Progress(Kind, name, h.Channel, LiveInstanceIds());
        var preview = Activator.Preview(name, h.Channel);
        return (JsonNode)new JsonObject
        {
            ["channel"] = h.Channel, ["version"] = h.Staged, ["summary"] = progress.Describe(), ["all_ready"] = progress.IsAllReady,
            ["failed"] = new JsonArray([.. progress.Failed.Select(f => (JsonNode)new JsonObject { ["instance"] = f.Instance, ["error"] = f.Error })]),
            ["losses"] = new JsonArray([.. (preview?.Losses ?? []).Select(l => (JsonNode)JsonValue.Create(l)!)]),
            ["needs_confirmation"] = (preview?.Losses.Count ?? 0) > 0,
            // what the staged version waits for an administrator for (a preflight, the readers a compatibility warning names); null when it activates by itself
            ["hold"] = Publisher.HoldOf(Kind, name, h.Channel)?.Reason,
        };
    })]);

    /// <summary>
    /// The connection slots the manifests declare, for each channel: the slots of the version the channel serves and of the one staged behind it (a staged version that declares an unbound slot is refused at activation, so the person binds
    /// before activating). One entry per channel and slot name: its kind, the tasks that use it and the versions that declare it. A manifest that cannot be read is left out.
    /// </summary>
    private JsonArray Slots(string name, IReadOnlyList<DefinitionHead> heads)
    {
        var rows = new JsonArray();
        foreach (var head in heads)
        {
            var found = new SortedDictionary<string, (string Kind, bool Read, SortedSet<string> Tasks, SortedSet<int> Versions)>(StringComparer.Ordinal);
            foreach (var version in new[] { head.Active, head.Staged }.OfType<int>().Distinct())
            {
                if (_store.Get(Kind, name, version) is not { } stored || PackageManifestReader.Load(stored.Content, $"{name}@{version}") is not { Ok: true, Manifest: { } manifest }) continue;
                foreach (var task in manifest.Tasks)
                    foreach (var slot in task.Connections)
                    {
                        if (!found.TryGetValue(slot.Name, out var entry)) found[slot.Name] = entry = (slot.Kind, true, [], []);
                        // read only when every task of every version that declares the slot says so (the same rule as the kind's slots)
                        if (slot.Access != SlotAccess.Read && entry.Read) found[slot.Name] = entry = entry with { Read = false };
                        entry.Tasks.Add(task.Name);
                        entry.Versions.Add(version);
                    }
            }

            foreach (var (slot, entry) in found)
                rows.Add(new JsonObject
                {
                    ["channel"] = head.Channel, ["slot"] = slot, ["kind"] = entry.Kind, ["access"] = entry.Read ? "read" : "write",
                    ["tasks"] = new JsonArray([.. entry.Tasks.Select(t => (JsonNode)JsonValue.Create(t)!)]),
                    ["versions"] = new JsonArray([.. entry.Versions.Select(v => (JsonNode)JsonValue.Create(v)!)]),
                });
        }

        return rows;
    }

    /// <summary>
    /// How a version runs, as the Packages screen labels it: <c>suite</c> (Provided by the suite), <c>sandboxed</c> (every task is written for hosted connections), <c>unsandboxed</c> (an administrator allowed the version: who
    /// and when) or <c>waiting</c> (a task is not written for hosted connections and no administrator has allowed the version, so its runs are refused). Null when the manifest cannot be read.
    /// Design: docs/integrations.md#how-a-package-runs
    /// </summary>
    private const string Waiting = "waiting";

    private JsonObject? Isolation(string name, int version)
    {
        if (_store.Get(Kind, name, version) is not { } stored || PackageManifestReader.Load(stored.Content, $"{name}@{version}") is not { Ok: true, Manifest: { } manifest }) return null;
        var files = Publisher.Artifacts(Kind, name, version).Select(a => a.Path).ToHashSet(StringComparer.Ordinal);
        if (DbDataKit.Runner.Execution.SuiteCode.Of(name, manifest.Launch, false, path => files.Contains(path.Replace('\\', '/'))) == DbDataKit.Runner.Execution.RunCode.Suite)
            return new JsonObject { ["runs_as"] = RunIsolation.Suite, ["label"] = RunIsolation.Label(RunIsolation.Suite) };
        var unhosted = manifest.Tasks.Where(t => !t.IsHosted).Select(t => t.Name).ToList();
        if (unhosted.Count == 0) return new JsonObject { ["runs_as"] = RunIsolation.Sandboxed, ["label"] = RunIsolation.Label(RunIsolation.Sandboxed) };
        var key = version.ToString(CultureInfo.InvariantCulture);
        var tasks = new JsonArray([.. unhosted.Select(t => (JsonNode)JsonValue.Create(t)!)]);
        // the channels that serve the version or have it staged, and what each allowed
        var channels = Publisher.HeadsOf(Kind, name).Where(h => h.Active == version || h.Staged == version).Select(h => h.Channel).ToHashSet(StringComparer.Ordinal);
        var allowed = Publisher.BindingStore.Read().Where(e => e.Kind == Kind && e.Name == name && e.RunWithoutSandbox.ContainsKey(key))
            .ToDictionary(e => e.Channel, e => e.RunWithoutSandbox[key], StringComparer.Ordinal);
        var waiting = channels.Where(c => !allowed.ContainsKey(c)).Order(StringComparer.Ordinal).ToList();
        var result = new JsonObject
        {
            ["runs_as"] = waiting.Count == 0 && allowed.Count > 0 ? RunIsolation.Unsandboxed : Waiting,
            ["label"] = waiting.Count == 0 && allowed.Count > 0 ? RunIsolation.Label(RunIsolation.Unsandboxed) : "Waiting for an administrator to allow it unsandboxed",
            ["tasks_not_hosted"] = tasks,
            ["allowed_in"] = new JsonArray([.. allowed.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => (JsonNode)new JsonObject
            {
                ["channel"] = a.Key, ["allowed_by"] = a.Value.By, ["allowed_at"] = a.Value.At.UtcDateTime.ToString("O"), ["note"] = a.Value.Note,
            })]),
            ["waiting_channels"] = new JsonArray([.. waiting.Select(c => (JsonNode)JsonValue.Create(c)!)]),
        };
        return result;
    }

    /// <summary>One integration: its versions, what each channel serves (active, previous, staged), the bindings, what each instance reports and the latest events. Null when there is no such package.</summary>
    public JsonObject? Describe(string name)
    {
        var versions = _store.Versions(Kind, name);
        if (versions.Count == 0) return null;
        var heads = Publisher.HeadsOf(Kind, name);
        var shared = Publisher.BindingsOf(Kind, name);
        return new JsonObject
        {
            ["kind"] = Kind,
            ["name"] = name,
            ["owner"] = Owner(name),
            ["latest_version"] = versions.Max(v => v.Version),
            ["versions"] = new JsonArray([.. versions.OrderByDescending(v => v.Version).Select(v => (JsonNode)new JsonObject
            {
                ["version"] = v.Version, ["hash"] = v.Hash, ["published_by"] = v.PublishedBy, ["published_at"] = v.PublishedAt.UtcDateTime.ToString("O"), ["note"] = v.Note,
                ["depends_on"] = new JsonArray([.. v.DependsOn.Select(d => (JsonNode)JsonValue.Create(d)!)]), ["files"] = Publisher.Artifacts(Kind, name, v.Version).Count,
                ["isolation"] = Isolation(name, v.Version),
            })]),
            ["channels"] = Channels(name),
            ["staging"] = Staging(name),
            ["bindings"] = new JsonArray([.. heads.SelectMany(h => Publisher.Bindings(h.Channel, Kind, name)).Select(b =>
            {
                // plan 27a IX17: a non-production channel that uses the connection production uses, and whether an administrator confirmed it
                var shares = Unconfirmed(shared).Any(u => u.Scope == PostureScope(name, b.Slot, b.Channel));
                return (JsonNode)new JsonObject { ["channel"] = b.Channel, ["slot"] = b.Slot, ["bound_to"] = b.BoundTo, ["revision"] = b.Revision, ["shares_production"] = shares, ["confirmed"] = shares && Confirmed(name, b.Slot, b.Channel) };
            })]),
            ["slots"] = Slots(name, heads),
            ["instances"] = new JsonArray([.. heads.SelectMany(h => Publisher.Status.List(Kind, name, h.Channel)).Select(s => (JsonNode)new JsonObject
            {
                ["instance"] = s.Instance, ["channel"] = s.Channel, ["version"] = s.Version, ["state"] = s.State, ["error"] = s.Error, ["note"] = s.Note, ["has_losses"] = s.HasLosses, ["at"] = s.At.UtcDateTime.ToString("O"), ["gone"] = s.Gone,
            })]),
            ["events"] = new JsonArray([.. Publisher.EventsOf(Kind, name).Select(e => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["action"] = e.Action, ["channel"] = e.Channel, ["version"] = e.Version, ["actor"] = e.ActorId, ["at"] = e.At.UtcDateTime.ToString("O"), ["note"] = e.Note,
            })]),
        };
    }

    // ---- audit

    private static readonly Dictionary<string, string> SharedVerbs = new(StringComparer.Ordinal)
    {
        ["definition.publish"] = PublishVerb, ["definition.upload"] = UploadVerb, ["definition.bind"] = BindVerb, ["definition.unbind"] = UnbindVerb, ["definition.activate"] = ActivateVerb,
        ["definition.switch"] = SwitchVerb, ["definition.rollback"] = RollbackVerb, ["definition.retire"] = RetireVerb, ["definition.prune"] = PruneVerb,
    };

    /// <summary>The shared API's audit callback as the runner's audit: its verbs (<c>runner.package.publish</c>), the target <c>package</c> with <c>name/channel</c> (an upload's target is the file's hash), the detail with the kind, name and channel.</summary>
    private void AuditShared(string verb, DbDataKit.State.Api.DefinitionsCaller caller, string kind, string name, string channel, string outcome, object? detail)
    {
        var actor = caller.Context is RunnerCaller known ? known.Actor : new RunnerActor(caller.Actor, null, "api", caller.ClientId);
        var (targetKind, targetId) = verb switch
        {
            "definition.upload" => ("artifact", name),
            "definition.prune" => ("package", name),
            _ => (name == "-" ? "setting" : "package", name == "-" ? kind : channel == "-" ? name : $"{name}/{channel}"),
        };
        var merged = Merge(new { kind = Kind, name, channel }, detail ?? new { });
        Record(SharedVerbs.GetValueOrDefault(verb, verb), actor, targetKind, targetId, outcome == "ok" ? AuditEvent.Ok : AuditEvent.Refused, merged);
    }

    /// <summary>Notes a call that a role or an owner rule refused: the call changed nothing.</summary>
    public void AuditRefused(string verb, RunnerActor actor, string targetKind, string targetId, string reason) =>
        Record(verb, actor, targetKind, targetId, AuditEvent.Refused, new { kind = Kind, status = 403, reason });

    private void Record(string verb, RunnerActor actor, string targetKind, string targetId, string outcome, object? detail) =>
        _audit.Record(new AuditEvent("person", actor.Id, verb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: targetKind, TargetId: targetId,
            Detail: detail is null ? null : JsonSerializer.Serialize(detail)));
}

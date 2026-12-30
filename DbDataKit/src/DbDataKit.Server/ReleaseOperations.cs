using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>The input of <c>release list</c>: it takes nothing.</summary>
public sealed record ReleaseListInput;

/// <summary>The input of an operation that acts on one release.</summary>
public sealed record ReleaseIdInput([property: Description("The release's id, as release list gives it.")] string Id);

/// <summary>One item of a release to make: a package on a Runner, or a definition on a Gateway, moved from one channel to the next.</summary>
public sealed record ReleaseItemInput(
    [property: Description("The server the item is promoted on: its id or name.")] string Target,
    [property: Description("The package's or the definition's name.")] string Name,
    [property: Description("The version to promote, 1 or more.")] int Version,
    [property: Description("The channel the version is read from, such as test.")] string FromChannel,
    [property: Description("The channel it is promoted to, such as prod.")] string ToChannel,
    [property: Description("The server the version is read from; the target itself when left out.")] string? Source = null,
    [property: Description("runner (a package) or gateway (a definition); runner when left out.")] string? Product = null,
    [property: Description("A Gateway definition's kind, such as semantic-model or dashboard; integration (a Runner package) when left out.")] string? Kind = null);

/// <summary>The input of <c>release create</c>.</summary>
public sealed record ReleaseCreateInput(
    [property: Description("What the release is called.")] string Name,
    [property: Description("The items, promoted in this order when the release starts.")] IReadOnlyList<ReleaseItemInput>? Items = null);

/// <summary>One item of a release, as it stands.</summary>
public sealed record ReleaseItemView(int Position, string Product, string Target, string? Source, string Kind, string Name, int Version, string FromChannel, string ToChannel, string State, string? Error, DateTimeOffset? FinishedAt);

/// <summary>A release, as the Releases screen shows it: who made and approved it (with their names) and each item's state.</summary>
public sealed record ReleaseView(
    string Id, string Name, string State, string CreatedBy, string CreatedByName, DateTimeOffset CreatedAt, string? ApprovedBy, string ApprovedByName, DateTimeOffset? ApprovedAt,
    int? StoppedAt, string? StoppedReason, DateTimeOffset UpdatedAt, IReadOnlyList<ReleaseItemView> Items);

/// <summary>The releases of this console.</summary>
public sealed record ReleaseList(IReadOnlyList<ReleaseView> Releases);

/// <summary>
/// The releases of the console as operations: list and show them, make a draft, approve it, start or resume it, abandon it. The Releases screen
/// (<see cref="ReleasesController"/>) and an agent call these through the pipeline as the signed-in person. Reading needs <c>viewer</c> on the console and
/// every change <c>admin</c>; the pipeline checks both. Approving also needs the administrator role on every item's target server, which the release
/// store checks as a rule of the release (the console gives no operation a caller's roles on another server yet). Starting and resuming promote each
/// item as the person, so each server decides again with the person's roles there.
/// Design: docs/agent-tools.md#the-consoles-releases
/// </summary>
public sealed class ReleaseOperations(ConsoleReleases releases, IUserAccounts users)
{
    private static Traits Changes => TraitTable.For(EffectClass.RepoFilesOnly);

    public Operation<ReleaseListInput, ReleaseList> List => new("release", "list", "Lists the releases of this console, each with its items and their states", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(new ReleaseList([.. releases.Store.List().Select(View)])))
    { Needs = [Need.OnServer(OperationRoles.Viewer)] };

    public Operation<ReleaseIdInput, ReleaseView> Show => new("release", "show", "Shows one release: who made and approved it, and each item's state and error", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(releases.Store.Get(input.Id) is { } release ? View(release) : throw NotFound($"There is no release '{input.Id}'.")))
    { Needs = [Need.OnServer(OperationRoles.Viewer)], TargetInput = ["id"] };

    public Operation<ReleaseCreateInput, ReleaseView> Create => new("release", "create", "Makes a draft release: packages on Runners and definitions on Gateways to move from one channel to the next, in order", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await CreateAsync(caller, input, ct))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["name"], Traits = Changes };

    public Operation<ReleaseIdInput, ReleaseView> Approve => new("release", "approve", "Approves a draft release; the approver needs the administrator role on every item's target server, and approves each action version in it", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await RefusableAsync(async () => View(await releases.ApproveAsync(input.Id, caller.Person, ct))))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], AsksEveryTime = true, Traits = Changes };

    public Operation<ReleaseIdInput, ReleaseView> Start => new("release", "start", "Starts an approved release: promotes its items in order as the person, stopping at the first that fails", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await RunAsync(caller, input.Id, resume: false, ct))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], AsksEveryTime = true, Traits = Changes };

    public Operation<ReleaseIdInput, ReleaseView> Resume => new("release", "resume", "Resumes a stopped release from the item it stopped at, as the person", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await RunAsync(caller, input.Id, resume: true, ct))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], AsksEveryTime = true, Traits = Changes };

    public Operation<ReleaseIdInput, ReleaseView> Abandon => new("release", "abandon", "Abandons a release that has not finished; its items that ran stay promoted", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(Refusable(() => View(releases.Store.Abandon(input.Id)))))
    { Needs = [Need.OnServer(OperationRoles.Admin)], TargetInput = ["id"], Traits = Changes | Traits.Deletes };

    /// <summary>Every operation of the releases, in the order the golden list of tools has them.</summary>
    public IReadOnlyList<Operation> All => [List, Show, Create, Approve, Start, Resume, Abandon];

    private async Task<ReleaseView> CreateAsync(OperationCaller caller, ReleaseCreateInput input, CancellationToken ct)
    {
        var items = (input.Items ?? []).Select(i =>
        {
            var product = string.IsNullOrWhiteSpace(i.Product) ? ConsoleReleases.Product : i.Product.Trim();
            var kind = string.IsNullOrWhiteSpace(i.Kind) ? (product == ConsoleReleases.Product ? ConsoleReleases.Kind : "") : i.Kind.Trim();
            return new ReleaseItem(0, product, i.Target, kind, i.Name, i.Version, i.FromChannel, i.ToChannel, Source: string.IsNullOrWhiteSpace(i.Source) ? null : i.Source);
        }).ToList();
        for (var n = 0; n < items.Count; n++)
            if (await releases.ProblemAsync(items[n], ct) is { } problem) throw new OperationFailedException($"Item {n + 1}: {problem}");
        return Refusable(() => View(releases.Store.Create(input.Name, caller.Person, items)));
    }

    private async Task<ReleaseView> RunAsync(OperationCaller caller, string id, bool resume, CancellationToken ct)
    {
        // the items are promoted as the person as the console knows them now: their console role is the ceiling the relay gives them on each server
        if (users.Get(caller.Person) is not { Enabled: true } user) throw new OperationFailedException("The person who starts a release must be able to sign in here.") { Reason = OperationFailures.Forbidden };
        try { return View(await releases.StartAsync(id, new RelayPerson(user.Id, user.DisplayName), resume, ct)); }
        catch (ReleaseRefusedException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
    }

    /// <summary>A refusal of the release store (a state that does not allow the step, or an input it does not take) as the operation's failure in its words.</summary>
    private static ReleaseView Refusable(Func<ReleaseView> act)
    {
        try { return act(); }
        catch (ReleaseRefusedException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        catch (ArgumentException ex) { throw new OperationFailedException(ex.Message, ex); }
    }

    private static async Task<ReleaseView> RefusableAsync(Func<Task<ReleaseView>> act)
    {
        try { return await act(); }
        catch (ReleaseRefusedException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        catch (ArgumentException ex) { throw new OperationFailedException(ex.Message, ex); }
    }

    private static OperationFailedException NotFound(string message) => new(message) { Reason = OperationFailures.NotFound };

    private ReleaseView View(ReleaseRecord r) => new(
        r.Id, r.Name, r.State, r.CreatedBy, releases.NameOf(r.CreatedBy), r.CreatedAt, r.ApprovedBy, releases.NameOf(r.ApprovedBy), r.ApprovedAt, r.StoppedAt, r.StoppedReason, r.UpdatedAt,
        [.. r.Items.Select(i => new ReleaseItemView(i.Position, i.Product, i.Target, i.Source, i.Kind, i.Name, i.Version, i.FromChannel, i.ToChannel, i.State, i.Error, i.FinishedAt))]);
}

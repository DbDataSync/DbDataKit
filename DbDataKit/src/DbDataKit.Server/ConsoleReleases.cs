using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>
/// The releases of the console (plan 21 CH02): a release spans the products of one install, so the console hosts the <c>releases</c> state module and runs its items. An item promotes a package (<c>integration</c> of a <c>runner</c>) or a Gateway's definition (<see cref="GatewayKinds"/>) on its target server from one
/// channel to the next, reading it from the item's source server (the target itself when none is named), through <see cref="ConsolePromotions"/> as the person who started or resumed the release.
/// <b>The approval permission of an item is the administrator role on its target server</b> (owner default, 2026-11-12): what the promotion itself needs there, as the person holds it (the identity home's roles, or the console's own, within what the server lets this console grant).
/// An item of trusted code (<see cref="GatewayDefinitionKinds.Trusted"/>) is approved on the target by the release's approver when it runs, so the version must exist when the release is approved (a version never changes, so
/// that approval covers exactly what was there).
/// </summary>
public sealed class ConsoleReleases(StateDatabase state, ConsoleInstances instances, ConsoleRelay relay, ConsolePromotions promotions, ConsoleServedPromotions served, IUserAccounts users)
{
    public const string Product = "runner";
    public const string Kind = DbDataKit.Runner.PackageManifest.DefinitionKind;
    /// <summary>The product of a Gateway item (owner decision, 2026-11-12: releases include the Gateway's definitions, approved by the administrator role on the item's target Gateway, as for a runner).</summary>
    public const string GatewayProduct = "gateway";

    /// <summary>The kinds of a Gateway's definitions a release promotes: <see cref="GatewayDefinitionKinds.Promoted"/>.</summary>
    public static IReadOnlyList<string> GatewayKinds => GatewayDefinitionKinds.Promoted;

    public ReleaseStore Store { get; } = new(state);

    private bool KnownServer(string server) => instances.Registry.Find(server) is not null;

    /// <summary>Whether the server is of the product the item names (a registered Gateway or runner).</summary>
    private async Task<string?> WrongProductAsync(string server, string product, CancellationToken ct)
    {
        var want = product == GatewayProduct ? ServerProducts.Gateway : ServerProducts.Runner;
        var found = instances.Registry.Find(server);
        if (found is null) return $"No server '{server}' is registered.";
        var actual = await relay.ProductOfAsync(found, ct);
        return actual == want || (actual is null && want == ServerProducts.Runner) ? null : $"'{found.Name}' is {(actual is null ? "not reachable, so it is not known to be" : $"a {actual} server, not")} {(want == ServerProducts.Gateway ? "a Gateway" : "a runner")}.";
    }

    /// <summary>Why an item cannot be part of a release, or null.</summary>
    public async Task<string?> ProblemAsync(ReleaseItem item, CancellationToken ct = default)
    {
        if (item.Product is not (Product or GatewayProduct)) return $"The console runs releases of '{Product}' and '{GatewayProduct}' items; '{item.Product}' is not one yet.";
        if (item.Product == Product && item.Kind != Kind) return $"The console promotes runner packages ('{Kind}'); '{item.Kind}' is not one.";
        if (item.Product == GatewayProduct && !GatewayKinds.Contains(item.Kind)) return $"The console promotes a Gateway's {string.Join(", ", GatewayKinds)}; '{item.Kind}' is not one.";
        if (string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.FromChannel) || string.IsNullOrWhiteSpace(item.ToChannel) || item.Version < 1) return $"An item names a {(item.Product == Product ? "package" : "definition")}, a version (1 or more) and the two channels.";
        if (!KnownServer(item.Target)) return $"No server '{item.Target}' is registered.";
        if (item.Source is { Length: > 0 } source && !KnownServer(source)) return $"No server '{source}' is registered.";
        if (await WrongProductAsync(item.Target, item.Product, ct) is { } target) return target;
        if (item.Source is { Length: > 0 } from && await WrongProductAsync(from, item.Product, ct) is { } other) return other;
        return null;
    }

    /// <summary>Whether the user holds the approval permission (the administrator role) on the item's target server: a runner's or a Gateway's alike, what the relay would let the person do there (the identity home's roles, or the console's within the server's ceiling).</summary>
    private sealed class Permissions(IUserAccounts users, ConsoleInstances instances, ConsoleRelay relay) : IReleaseApprovalPermissions
    {
        public bool Holds(string approver, ReleaseItem item)
        {
            if (users.Get(approver) is not { Enabled: true } user) return false;
            return instances.Registry.Find(item.Target) is { } instance && ServerRoles.Allows(relay.RolesHeldOn(instance, user.Id), ServerRole.Admin);
        }
    }

    public async Task<ReleaseRecord> ApproveAsync(string id, string approver, CancellationToken ct)
    {
        var permissions = new Permissions(users, instances, relay);
        if (Store.Get(id) is { State: ReleaseStates.Draft } release && release.Items.All(i => permissions.Holds(approver, i)))
        {
            foreach (var item in release.Items.Where(IsTrusted))
            {
                var source = item.Source ?? item.Target;
                bool held;
                try { held = await promotions.HasVersionAsync(source, item.Kind, item.Name, item.Version, PersonOf(approver), ct); }
                catch (DefinitionPromotionException ex) { throw new ReleaseRefusedException($"{item.Describe()} cannot be read to be approved: {ex.Message}", ex); }
                if (!held) throw new ReleaseRefusedException($"{item.Describe()}: '{source}' has no version {item.Version} of the {item.Kind} '{item.Name}'. Approving a release approves each {item.Kind} version in it, so it is approved once the version exists.");
            }
        }

        return Store.Approve(id, approver, permissions);
    }

    private static bool IsTrusted(ReleaseItem item) => item.Product == GatewayProduct && GatewayDefinitionKinds.Trusted.Contains(item.Kind);

    private RelayPerson PersonOf(string id) => new(id, users.Get(id)?.DisplayName ?? id);

    /// <summary>Runs (or resumes) the release as <paramref name="person"/>: each item is a promotion made with that person's roles.</summary>
    public Task<ReleaseRecord> StartAsync(string id, RelayPerson person, bool resume, CancellationToken ct)
    {
        var runner = new ReleaseRunner(Store, new ItemRunner(promotions, served, person, PersonOf));
        return resume ? runner.ResumeAsync(id, ct) : runner.StartAsync(id, ct);
    }

    /// <summary>Promotes one item through <see cref="ConsolePromotions"/>; a refusal of either group is the item's failure, in the group's words.</summary>
    /// <remarks>
    /// An item of trusted code is promoted staged, then approved and made active as the release's approver. A Runner package goes through the checks a deploy makes (<see cref="ConsoleServedPromotions"/>): into a production channel its
    /// preflight and the Runner's checks of an activation (a required trial run). The item is done only once the version serves in the item's channel.
    /// </remarks>
    public sealed class ItemRunner(ConsolePromotions promotions, ConsoleServedPromotions served, RelayPerson person, Func<string, RelayPerson> approver) : IReleaseItemRunner
    {
        public async Task<ReleaseItemResult> RunAsync(ReleaseRecord release, ReleaseItem item, CancellationToken cancellationToken)
        {
            var request = new PromoteRequest(item.Kind, item.Name, item.FromChannel, item.ToChannel, item.Version, Note: $"release '{release.Name}', item {item.Position}");
            try
            {
                if (IsTrusted(item))
                {
                    var done = await promotions.PromoteAsync(item.Source ?? item.Target, item.Target, request with { Mode = "stage" }, person, cancellationToken);
                    await promotions.ApproveAndActivateAsync(item.Target, item.Kind, item.Name, done.Done.TargetVersion, item.ToChannel, approver(release.ApprovedBy!), cancellationToken);
                    return ReleaseItemResult.Success;
                }

                var moved = await served.PromoteAsync(item.Source ?? item.Target, item.Target, request, person, cancellationToken, untilServed: true);
                return moved.Activation == "waiting"
                    ? ReleaseItemResult.Failure($"{moved.Message} It is not serving yet, so the item is not done: resume the release once it serves.")
                    : ReleaseItemResult.Success;
            }
            catch (DefinitionPromotionException ex) when (ex.Code == ConsoleServedPromotions.PreflightCode)
            {
                // recovery: a refusal is the item's failure, which the release keeps as the reason it stopped at this item
                return ReleaseItemResult.Failure($"{ex.Message} A release does not activate it past the errors: an administrator activates it on the Runner (the activation records who), then the release is resumed.");
            }
            catch (DefinitionPromotionException ex)
            {
                // recovery: a refusal is the item's failure, which the release keeps as the reason it stopped at this item
                return ReleaseItemResult.Failure(ex.Message);
            }
        }
    }

    /// <summary>The name a person goes by, for a screen (ids are what the release stores).</summary>
    public string NameOf(string? id) => id is null ? "" : users.Get(id)?.DisplayName ?? id;
}

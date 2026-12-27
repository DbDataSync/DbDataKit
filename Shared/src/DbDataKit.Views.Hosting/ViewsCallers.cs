using DbDataKit.Serving;

namespace DbDataKit.Views.Hosting;

/// <summary>
/// What an app's token narrows a caller to (plan 32 section 5 item 1: the apps host calls the module with the app's scoped token, "which narrows"): the app instance, and the semantic models its approved manifest names
/// (<c>semantic: [sales]</c>). A document that queries a model outside the list is not opened or rendered for the app, whatever the person behind it may do; the person's rows are still the serving core's to decide.
/// </summary>
/// <param name="Instance">The app instance.</param>
/// <param name="Models">The semantic models its manifest lists.</param>
/// <param name="Writes">The entities its manifest gives <c>write</c> or <c>change request</c>, as <c>model/entity</c>: an action's <c>change</c> may touch only these (plan 32 DBR53); null carries no write scope, so no change.</param>
/// <param name="Label">What the audit says the app is: its name and version as the approval gives them (<c>sales-portal 3</c>); the instance when null.</param>
/// <param name="Tasks">The tasks of the linked Runner group its manifest lists under <c>runner</c>, as <c>package/task</c>: an action's <c>task</c> may start only these; null or empty: none.</param>
public sealed record ViewsAppScope(string Instance, IReadOnlyCollection<string> Models, IReadOnlyCollection<string>? Writes = null, string? Label = null, IReadOnlyCollection<string>? Tasks = null)
{
    /// <summary>What the host says about a change to each Store model the app uses; a model that is not listed is written as it is asked.</summary>
    public IReadOnlyDictionary<string, ViewsAppStore>? Stores { get; init; }

    public bool Allows(string model) => Models.Contains(model, StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the manifest lists the task <paramref name="package"/>/<paramref name="task"/>.</summary>
    public bool AllowsTask(string package, string task) => Tasks is { } tasks && tasks.Contains($"{package}/{task}", StringComparer.Ordinal);
}

/// <summary>
/// A change an app's instance makes to one Store model: kept in <see cref="Draft"/> (null: made to the data), refused with <see cref="Refusal"/>, and for the entities of <see cref="ProposeOnly"/> never applied at once but kept as a change request.
/// </summary>
public sealed record ViewsAppStore(string? Draft, string? Refusal, IReadOnlyCollection<string> ProposeOnly);

/// <summary>
/// Who is calling the module: the serving core's <see cref="ServingCaller"/> (identity, roles, attributes: what every request runs under) and, for an app's token, the narrowing. <see cref="Caller"/> is what the access rules key on;
/// a narrowed principal's caller carries the claim <c>app</c> (the instance) added by the module, so a cached result is never shared between the person's own session and the same person inside an app.
/// <see cref="Groups"/> are the groups the person is in when the host's callers have no roles (the Gateway's: the identity home's groups); a person's own documents are shared to a group by them (null: the caller's roles).
/// </summary>
public sealed record ViewsPrincipal(ServingCaller Caller, ViewsAppScope? App = null, IReadOnlyCollection<string>? Groups = null);

/// <summary>
/// Turns what a request carries into a principal: the same tokens as the rest of the serving layer (a console token, a personal access token, an access token of the identity home, an app's token). The host that mounts the
/// module supplies it (the Gateway's <c>HomeCallers</c> is the one for the identity home); the module checks nothing itself and trusts nothing but what this returns.
/// </summary>
public interface IViewsCallers
{
    /// <param name="authorization">The <c>Authorization</c> header as sent, or null.</param>
    /// <param name="clientAddress">Where the call came from, for the host's login throttle.</param>
    /// <param name="cancellationToken">Stops the check.</param>
    /// <returns>The principal, or null when the credentials identify nobody (the module answers 401 and says nothing of why).</returns>
    ValueTask<ViewsPrincipal?> AuthenticateAsync(string? authorization, string? clientAddress, CancellationToken cancellationToken);
}

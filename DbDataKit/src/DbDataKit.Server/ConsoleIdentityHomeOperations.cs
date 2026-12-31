using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Server;

/// <summary>A Gateway the console manages, as a choice of identity home.</summary>
public sealed record IdentityHomeGateway(string Id, string Name, string? Group);

/// <summary>Where the console signs people in.</summary>
/// <param name="Setting">What <c>identity.home</c> of <c>settings.yaml</c> names; null when it names none.</param>
/// <param name="Server">The id of the Gateway whose home people sign in through; null while there is none.</param>
/// <param name="Name">That Gateway's name.</param>
/// <param name="Issuer">The home's address.</param>
/// <param name="Problem">Why the home is not the one the setting names, or why the setting cannot be read; null when nothing is wrong.</param>
/// <param name="Gateways">The Gateways a person can choose.</param>
public sealed record IdentityHomeShown(string? Setting, string? Server, string? Name, string? Issuer, string? Problem, IReadOnlyList<IdentityHomeGateway> Gateways);

public sealed record IdentityHomeShowInput;

/// <param name="Gateway">The Gateway group whose home people sign in through: the group's name, or the server's id or name.</param>
public sealed record IdentityHomeSetInput(string Gateway);

/// <summary>The home now signed in through.</summary>
/// <param name="Warning">What the person has left to do at the old home; null when nothing.</param>
public sealed record IdentityHomeChosen(string Server, string Name, string Issuer, string? Warning);

/// <summary>The console's identity home as its operations use it (<see cref="ConsoleHome"/>): what a person asks of it, apart from how the console calls a Gateway as itself to do it.</summary>
public interface IIdentityHomeChoice
{
    /// <summary>The setting, the home signed in through, and the Gateways a person can choose.</summary>
    IdentityHomeShown Show();

    /// <summary>Signs people in through the home of the Gateway group <paramref name="gateway"/> names from now on.</summary>
    Task<IdentityHomeChosen> ChooseAsync(string gateway, CancellationToken ct = default);
}

/// <summary>
/// The console's identity home as operations, for the Users screen, <c>setup identity-home</c> and agents: <c>identity-home show|set</c>.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
/// <param name="home">The console's home; null only to describe the operations with no console running.</param>
public sealed class ConsoleIdentityHomeOperations(IIdentityHomeChoice? home)
{
    private static OperationNeed Admin => Need.OnServer(OperationRoles.Admin);

    public Operation<IdentityHomeShowInput, IdentityHomeShown> Show => new("identity-home", "show", "Says which Gateway group's identity home people sign in to the console through, and which Gateways can be chosen", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(home!.Show()))
    { Needs = [Admin] };

    public Operation<IdentityHomeSetInput, IdentityHomeChosen> Set => new("identity-home", "set",
        "Signs people in to the console through another Gateway group's identity home: everyone signed in through the home before is signed out, and the break-glass administrators still sign in", EffectClass.RepoFilesOnly,
        async (_, input, ct) => await home!.ChooseAsync(input.Gateway, ct))
    // beside the setting it writes a client at the Gateway, and it ends the sessions of the old home and removes the console's client there
    { Needs = [Admin], TargetInput = ["gateway"], AsksEveryTime = true, Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.WritesData | Traits.Deletes };

    public IReadOnlyList<Operation> All => [Show, Set];
}

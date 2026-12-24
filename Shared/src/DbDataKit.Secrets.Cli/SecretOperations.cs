using System.ComponentModel;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Secrets.Cli;

/// <summary>The input of <c>secret set</c>.</summary>
public sealed record SecretSetInput(
    [property: Description("The secret's name, such as dbdatakit:server:state:host.")] string Name,
    [property: Description("The value. It is never written to the audit, a log or an answer.")] string Value);

/// <summary>The input of <c>secret list</c>.</summary>
public sealed record SecretListInput([property: Description("The names to list start with this; dbdatakit: when left out.")] string? Prefix = null);

/// <summary>The input of <c>secret delete</c>.</summary>
public sealed record SecretDeleteInput([property: Description("The secret's name.")] string Name);

/// <summary>The input of <c>secret check</c>.</summary>
public sealed record SecretCheckInput([property: Description("The secret names or references to resolve; every one the configuration holds when left out.")] IReadOnlyList<string>? References = null);

/// <summary>The secret a call wrote or deleted, by name.</summary>
public sealed record SecretNamed(string Name);

/// <summary>The secrets <c>secret list</c> found.</summary>
public sealed record SecretListing(IReadOnlyList<SecretListed> Secrets);

/// <summary>What <c>secret check</c> found.</summary>
public sealed record SecretCheckResult(IReadOnlyList<SecretChecked> References);

/// <summary>
/// A service's own store as operations: <c>secret set</c>, <c>list</c>, <c>delete</c> and <c>check</c>, the bootstrap and recovery secrets the service needs before it reaches the
/// console (its state login, its certificate's password). A running service answers them on its local channel, so its <c>secret</c> command changes the store through the
/// process that holds it; they are never offered on the web or to agents. Each opens the store with <paramref name="open"/>, the same <see cref="SecretCli"/> the command line
/// uses, so there is one way each is done. The audit, when the pipeline has one, records the secret's name and never its value.
/// Design: docs/host-service.md#a-services-own-commands
/// </summary>
public sealed class SecretOperations(Func<SecretCli> open)
{
    public Operation<SecretSetInput, SecretNamed> Set => new("secret", "set", "Stores one secret of the service's own store", EffectClass.RepoFilesOnly,
        (_, input, ct) => Run(async () => new SecretNamed((await open().StoreAsync(input.Name, input.Value, ct).ConfigureAwait(false)).ToString())))
    { Needs = Admin, TargetInput = ["name"], Text = written => $"stored {written.Name}" };

    public Operation<SecretListInput, SecretListing> List => new("secret", "list", "Names of the service's own secrets, with when each was written, never values", EffectClass.OfflineOnly,
        async (_, input, ct) => new SecretListing(await open().ListedAsync(input.Prefix, ct).ConfigureAwait(false)))
    { Needs = Admin, Text = listing => string.Join('\n', listing.Secrets.Select(SecretCli.ListLine)) };

    public Operation<SecretDeleteInput, SecretNamed> Delete => new("secret", "delete", "Removes one secret of the service's own store", EffectClass.RepoFilesOnly,
        (_, input, ct) => Run(async () => new SecretNamed((await open().RemoveAsync(input.Name, ct).ConfigureAwait(false)).ToString())))
    { Needs = Admin, TargetInput = ["name"], Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes, Text = deleted => $"deleted {deleted.Name}" };

    public Operation<SecretCheckInput, SecretCheckResult> Check => new("secret", "check", "Whether each reference resolves, never a value", EffectClass.OfflineOnly,
        (_, input, ct) => Run(async () => new SecretCheckResult(await open().CheckedAsync(input.References ?? [], ct).ConfigureAwait(false))))
    { Needs = Admin };

    /// <summary>The four, in the order the command line lists them.</summary>
    public IReadOnlyList<Operation> All => [Set, List, Delete, Check];

    // the service's own store is its administrator's, whatever the effect class would ask for
    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    // a name or reference that is not one is the caller's to fix: said as the operation's failure
    private static async Task<T> Run<T>(Func<Task<T>> body)
    {
        try { return await body().ConfigureAwait(false); }
        catch (ArgumentException ex) { throw new OperationFailedException(ex.Message, ex); }
    }
}

using DbDataKit.Cli;

namespace DbDataStore.Server;

/// <summary>
/// What <c>dbdatastore</c> answers without <c>--runner</c>. The program is the runtime of a Store model's package (<see cref="StoreRunnerEntry"/>) and a command line on a
/// folder (<see cref="Router"/>: a model put into it, its tables made, the model published to the Gateways it is paired with, over the Gateway's per-kind routes until plan 30 PB02 retires them).
/// </summary>
public static class StoreCli
{
    public const string Program = "dbdatastore";

    private const string Authoring = "a Store model is authored in a store project of the Workspace (dbdataworkspace)";
    private const string Deploy = "its tables are created, expanded and contracted from the Deploy tab of the store workspace, as the Runner tasks deploy and contract of the model's package (dbdatastore --runner is that task's runtime)";
    private const string Rows = "its rows are written on the Rows tab against a Gateway's store module, and change requests are decided on the console's Approvals page";

    /// <summary>What the program is now, first in its help.</summary>
    public static string About => $"{Program} is the runtime a Runner starts for the tasks of a Store model's package ({Program} {StoreRunnerEntry.Flag}) and a command line on a folder of models. {Capitalised(Authoring)}; {Deploy}; {Rows}.";

    /// <summary>The command line on a folder (<c>--repo</c>, by default <see cref="StoreSettings.DefaultDirectory"/>): <c>model put|publish|unpublish</c>, <c>storage create</c>, <c>gateway add|list|remove</c>; and <c>project sample</c> on a store project's folder.</summary>
    public static NounRouter Router(Func<string, string?>? environment = null) => new(Program,
        [StoreAdminCommand.Model(), StoreAdminCommand.Storage(), StoreAdminCommand.Proxy(), StoreSampleCommand.Project()],
        typeof(StoreCli).Assembly.GetName().Version?.ToString() ?? "0", () => DbDataKit.State.SuiteEnvironment.OldNameProblem(environment));

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args is [] or ["help" or "--help" or "-h"]) await output.WriteLineAsync(About + "\n");
        return await Router().RunAsync(args, new CliContext(output, error, Console.In));
    }

    private static string Capitalised(string text) => char.ToUpperInvariant(text[0]) + text[1..];
}

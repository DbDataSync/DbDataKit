using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataGateway.Server.Management;

/// <summary>The input of <c>views-export install</c>.</summary>
public sealed record GatewayExportInstallInput(
    [property: Description("The release to install; leave out for the one that matches this Gateway.")] string? Version = null,
    [property: Description("Install again over a component that is installed.")] bool Force = false);

/// <summary>
/// The operations of the Gateway's export component (<c>views-export show|install</c>), the headless browser and fonts its reports and PDFs are printed with: what the server settings screen shows and its
/// Install button does, and what an agent does on the console. The pipeline checks each needs <c>admin</c>.
/// Design: docs/agent-tools.md#the-gateways-tools
/// </summary>
/// <param name="export">The export component of this Gateway.</param>
/// <param name="caller">The person of the call being run: the install is audited and committed as theirs.</param>
public sealed class GatewayExportOperations(GatewayExportManagement export, Func<ManagementCaller> caller)
{
    public Operation<GatewayAdminNoInput, JsonObject> Show => new("views-export", "show", "Shows whether PDF export is installed on this Gateway, which release and browser it is, and how the last install went", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(export.Body()))
    { Needs = [Need.OnServer(OperationRoles.Admin)], DataSchema = AccessSchemas.ExportState };

    public Operation<GatewayExportInstallInput, JsonObject> Install => new("views-export", "install", "Downloads and installs the PDF export component from the Gateway's release address, in the background, and sets views.export to it",
        EffectClass.RepoFilesOnly, (_, input, _) => Task.FromResult(export.Start(input.Version, input.Force, caller())))
    { Needs = [Need.OnServer(OperationRoles.Admin)], AsksEveryTime = true, Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Elevated, DataSchema = AccessSchemas.ExportState };

    /// <summary>Every operation of the export component, in the order of the golden list.</summary>
    public IReadOnlyList<Operation> All => [Show, Install];
}

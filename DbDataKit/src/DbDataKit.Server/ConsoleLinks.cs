using System.Text.Json;
using DbDataKit.Config.Yaml;
using DbDataKit.Operations;
using DbDataKit.Runner.Api;
using DbDataKit.Serving;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>
/// A link of a Runner group with a Gateway group, as files in the console's configuration repository: the Gateway group and its address in the Runner group's
/// <c>gateways</c> (<c>runner.yaml</c>), and the trust policy rule that lets the Runner group call the Gateway group in the areas <c>data</c> (a
/// data-change notice) and <c>lineage</c>. Nothing is sent to either server: the Runner group takes its settings on the console's next pass, and every
/// peer takes the policy the console then publishes, so the Runner's call is checked by the Gateway against the policy like any other peer's call.
/// Design: docs/suite-trust.md#a-runner-group-and-a-gateway-group
/// </summary>
public static class ConsoleLinks
{
    /// <summary>The areas of a Gateway a linked Runner group calls.</summary>
    public static IReadOnlyList<string> Areas { get; } = [GatewayPeerAreas.Data, GatewayPeerAreas.Lineage];

    /// <summary>
    /// Writes the link into the repository at <paramref name="directory"/>: returns the two files' paths in it, the policy rule added (null when
    /// the policy already allowed the call), and the entry in the Runner group's <c>gateways</c> (<c>gateway/edge https://gw.example.com:7810</c>).
    /// </summary>
    public static (string RunnerFile, string PolicyFile, string? Rule, string Entry) Write(string directory, RegisteredInstance runner, RegisteredInstance gateway)
    {
        if (runner.Group is not { Length: > 0 } from || gateway.Group is not { Length: > 0 } to)
            throw new OperationFailedException($"A link names both servers' groups, and {(runner.Group is null ? runner.Name : gateway.Name)} has none; join it again with a token, which names its group.");
        var address = new SuiteAddress(SuiteKinds.Gateway, to, new Uri(gateway.Url.GetLeftPart(UriPartial.Authority) + "/")).ToString();
        var runnerFile = ConsoleConfigDistribution.FolderOf(runner.InstanceId) + RunnerGroupConfig.FileName;
        var runnerPath = Path.Combine(directory, runnerFile);
        var text = File.Exists(runnerPath) ? File.ReadAllText(runnerPath) : $"{GroupConfigFile.SchemaKey}: {RunnerGroupConfig.Format}\n";
        var (values, problem) = GroupConfigFile.Parse(text, runnerFile, RunnerGroupConfig.Format, RunnerGroupConfig.Keys);
        if (problem is not null) throw new OperationFailedException($"The Runner group's settings do not read, so the link is not written: {problem}");
        var gateways = (values.GetValueOrDefault(RunnerGroupConfig.GatewaysKey) as IReadOnlyList<string> ?? []).ToList();
        if (!gateways.Contains(address, StringComparer.OrdinalIgnoreCase))
        {
            gateways.Add(address);
            if (values.ContainsKey(RunnerGroupConfig.GatewaysKey)) text = Edited(YamlEditor.Remove(text, RunnerGroupConfig.GatewaysKey, runnerFile), runnerFile);
            text = Edited(YamlEditor.Set(text, RunnerGroupConfig.GatewaysKey, YamlValue.Raw(GroupConfigFile.ListLeaf(gateways)), runnerFile), runnerFile);
            Directory.CreateDirectory(Path.GetDirectoryName(runnerPath)!);
            File.WriteAllText(runnerPath, text);
        }

        var policyPath = Path.Combine(directory, TrustPolicy.FileName);
        var policyText = File.Exists(policyPath) ? File.ReadAllText(policyPath) : $"schema: {TrustPolicy.Schema}\n";
        var policy = TrustPolicy.Read(policyText, TrustPolicy.FileName);
        var caller = SuiteName.Of(SuiteKinds.Runner, from, "x");
        var service = SuiteName.Of(SuiteKinds.Gateway, to, "x");
        if (Areas.All(a => policy.MayCall(caller, service, a))) return (runnerFile, TrustPolicy.FileName, null, address);
        var rule = $"{{ caller: {SuiteKinds.Runner}/{from}, call: {SuiteKinds.Gateway}/{to}, areas: [{string.Join(", ", Areas)}] }}";
        policyText = policy.Rules.Count == 0 && !HasRules(policyText)
            ? policyText.TrimEnd('\n') + $"\nrules:\n  - {rule}\n"
            : Edited(YamlEditor.Insert(policyText, "rules", YamlValue.Raw(rule), file: TrustPolicy.FileName), TrustPolicy.FileName);
        // the edited text is read again: a policy that would not read is never written
        TrustPolicy.Read(policyText, TrustPolicy.FileName);
        File.WriteAllText(policyPath, policyText);
        return (runnerFile, TrustPolicy.FileName, rule, address);
    }

    private static bool HasRules(string text) => text.Split('\n').Any(l => l.StartsWith("rules:", StringComparison.Ordinal));

    private static string Edited(EditResult edit, string file) =>
        edit.Text ?? throw new OperationFailedException($"{file} could not be changed for the link: {edit.Problem?.Message ?? "no reason given"}.");
}

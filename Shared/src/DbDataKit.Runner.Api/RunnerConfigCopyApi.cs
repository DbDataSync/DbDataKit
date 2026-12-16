using System.Text.Json;
using DbDataKit.Config.Git;
using DbDataKit.Config.Yaml;
using DbDataKit.Connections;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Runner.Api;

/// <summary>
/// The runner's local copy of its part of the console's configuration: the files of its <c>connections/</c> folder, which a run reads its connections
/// from. The console reads the copy and puts its part in place through <c>GET</c> and <c>PUT /api/v1/config/copy</c> (<see cref="ConfigCopyApi"/>), both an
/// administrator's; a part is taken only when every file in it loads as a connection, and each part taken or refused is in the runner's audit with the
/// commit. The runner keeps running from the files while the console is down.
/// Design: docs/configuration.md#the-central-repository-and-the-local-copies
/// </summary>
public static class RunnerConfigCopyApi
{
    /// <summary>The paths of the runner's folder the copy owns.</summary>
    public static readonly IReadOnlyList<string> Roots = ["connections/"];

    /// <summary>The runner's copy in its volume <paramref name="directory"/>, the folder that holds <c>connections/</c>.</summary>
    public static LocalConfigCopy Open(string directory) => new(directory, Roots);

    /// <summary>Why the runner cannot run from these files, or null: each must load as a connection (<c>connection/N</c>), as a run reads it.</summary>
    public static string? Check(IReadOnlyDictionary<string, string> files)
    {
        var problems = new List<string>();
        foreach (var (path, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (!path.EndsWith(".yaml", StringComparison.Ordinal) && !path.EndsWith(".yml", StringComparison.Ordinal)) { problems.Add($"{path}: a connection is a .yaml file."); continue; }
            var load = ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, path);
            if (!load.Ok) problems.Add($"{path}: {string.Join(" ", load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.Line > 0 ? $"line {d.Line}: {d.Message}" : d.Message))}");
        }
        return problems.Count == 0 ? null : "The runner cannot run from these files: " + string.Join("; ", problems);
    }

    /// <param name="changed">Called after a part was put in place (the runner checks its connections again).</param>
    public static void Map(IEndpointRouteBuilder app, LocalConfigCopy copy, StateDatabase state, RunnerCallerResolver callerOf, string serviceId = RunnerNames.ServiceId, Action? changed = null)
    {
        var audit = new AuditLog(state, serviceId);
        app.MapMethods(ConfigCopyApi.Route, ["GET", "PUT"], async (HttpContext context) =>
        {
            var caller = callerOf(context);
            var method = context.Request.Method;
            if (!caller.Authorize(ServerRole.Admin).Allowed)
            {
                if (method == "PUT") Record(audit, caller.Actor, AuditEvent.Refused, new { status = 403 });
                return Results.Json(ConfigCopyApi.Error("This needs the admin role."), statusCode: 403);
            }
            string? body = null;
            if (method == "PUT")
                using (var reader = new StreamReader(context.Request.Body)) body = await reader.ReadToEndAsync(context.RequestAborted);
            var (status, answer) = ConfigCopyApi.Handle(copy, method, body, Check, _ => changed?.Invoke());
            if (method == "PUT")
                Record(audit, caller.Actor, status == 200 ? AuditEvent.Ok : AuditEvent.Refused,
                    status == 200 ? new { commit = (string?)answer["held"]?["commit"] } : (object)new { status, reason = (string?)answer["error"] });
            return Results.Json(answer, statusCode: status);
        });
    }

    private static void Record(AuditLog audit, RunnerActor actor, string outcome, object detail) =>
        audit.Record(new AuditEvent("person", actor.Id, ConfigCopyApi.ApplyVerb, outcome, ViaKind: actor.ViaKind, ViaId: actor.ViaId, TargetKind: "config", TargetId: "connections/",
            Detail: JsonSerializer.Serialize(detail)));
}

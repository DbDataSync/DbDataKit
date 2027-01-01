using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Deploy;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Server;

/// <summary>What became of one preview when its draft ended: retired, or kept with the Gateway's refusal.</summary>
public sealed record PreviewRetired(string Target, string Instance, bool Retired, IReadOnlyList<string> DraftModels, string? Error);

/// <summary>
/// When the console relays a draft's merge or abandon to a Workspace server and the server takes it, the console retires each preview instance its deploy
/// records name for that draft, as the person who merged or abandoned it: the instance on its Gateway, then the preview's Store draft layer there
/// (<see cref="AppDeploy.RetirePreviewAsync"/>). Each record of the preview keeps what happened (<c>retired</c>, or <c>retire_error</c> with the Gateway's
/// words), so the draft's deploys say it; a preview the person may not remove stays, and an administrator of that Gateway removes it.
/// Every attempt is audited (<c>preview.retire</c>).
/// Design: docs/publishing.md#channels
/// </summary>
public sealed class ConsolePreviewRetirement(ConsoleDeploys deploys, ConsoleInstances instances, ConsolePromotions promotions, AuditLog audit)
{
    public const string AuditVerb = "preview.retire";

    /// <summary>
    /// Retires the previews of the draft <paramref name="draft"/> of the workspace <paramref name="workspace"/> on <paramref name="workspaceServer"/>, as <paramref name="person"/>: those of every
    /// project of the workspace, since a draft is the whole workspace's. A deploy names its project by its key (<see cref="WorkspaceProjectKey"/>).
    /// </summary>
    public async Task<IReadOnlyList<PreviewRetired>> RetireAsync(RegisteredInstance workspaceServer, string workspace, string draft, RelayPerson person, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(workspaceServer);
        ArgumentNullException.ThrowIfNull(person);
        var previews = deploys.Store.List(workspaceServer.InstanceId, null, draft)
            .Where(d => WorkspaceProjectKey.Split(d.Project).Workspace == workspace)
            .Where(d => d.Outcome == AuditEvent.Ok && d.Mode == "preview")
            .Select(d => (Record: d, Answer: Parse(d.Answer)))
            .Where(p => (string?)p.Answer?["instance"] is { Length: > 0 } && p.Answer!["retired"] is null)
            .GroupBy(p => (p.Record.Target, Instance: (string)p.Answer!["instance"]!))
            .ToList();
        var outcomes = new List<PreviewRetired>();
        foreach (var preview in previews)
        {
            var (targetId, name) = preview.Key;
            var targetName = preview.First().Record.TargetName;
            PreviewRetired outcome;
            try
            {
                var target = instances.Registry.Find(targetId) ?? throw new DeployException($"The Gateway {targetName} is no longer registered with the console.", 404);
                var link = promotions.LinkFor(target.InstanceId, person) ?? throw new DeployException($"The Gateway {targetName} is no longer registered with the console.", 404);
                var models = await AppDeploy.RetirePreviewAsync(link, new DeployTarget(target.Name, target.Url.ToString().TrimEnd('/'), target.InstanceId, DeployProducts.Gateway), name, ct);
                outcome = new PreviewRetired(targetName, name, true, models, null);
            }
            catch (DeployException ex)
            {
                // recovery: the preview stays; its deploy records and the audit say why, so the draft's deploys show it
                outcome = new PreviewRetired(targetName, name, false, [], ex.Message);
            }
            var at = DateTimeOffset.UtcNow.UtcDateTime.ToString("O");
            foreach (var (record, answer) in preview)
            {
                var revised = answer!.DeepClone().AsObject();
                if (outcome.Retired)
                {
                    revised["retired"] = new JsonObject { ["by"] = person.Name ?? person.Id, ["at"] = at, ["draft_models"] = new JsonArray([.. outcome.DraftModels.Select(m => (JsonNode?)m)]) };
                    revised.Remove("retire_error");
                }
                else revised["retire_error"] = outcome.Error;
                deploys.Store.Revise(record.Id, record.Mode, revised.ToJsonString());
            }
            audit.Record(new AuditEvent("user", person.Id, AuditVerb, outcome.Retired ? AuditEvent.Ok : AuditEvent.Refused, TargetKind: "server", TargetId: targetId,
                Detail: JsonSerializer.Serialize(new { workspace_server = workspaceServer.InstanceId, workspace, draft, instance = name, draft_models = outcome.DraftModels, error = outcome.Error })));
            outcomes.Add(outcome);
        }
        return outcomes;
    }

    /// <summary>The workspace and the draft a relayed call ends, when it is a draft's merge (<c>POST .../workspaces/{w}/drafts/{d}/merge</c>) or abandon (<c>DELETE .../workspaces/{w}/drafts/{d}</c>); null for any other call.</summary>
    public static (string Workspace, string Draft)? DraftEndedBy(string method, string path)
    {
        var parts = path.Trim('/').Split('/');
        if (parts is ["api", "v1", "workspaces", var workspace, "drafts", var draft, "merge"] && method == "POST") return (Uri.UnescapeDataString(workspace), Uri.UnescapeDataString(draft));
        if (parts is ["api", "v1", "workspaces", var w, "drafts", var d] && method == "DELETE") return (Uri.UnescapeDataString(w), Uri.UnescapeDataString(d));
        return null;
    }

    private static JsonObject? Parse(string? answer)
    {
        try { return string.IsNullOrEmpty(answer) ? null : JsonNode.Parse(answer) as JsonObject; }
        catch (JsonException)
        {
            // recovery: an answer kept as it came that is not JSON names no preview
            return null;
        }
    }
}

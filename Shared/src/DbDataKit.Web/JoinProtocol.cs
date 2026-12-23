using System.Text.Json.Nodes;

namespace DbDataKit.Web.Trust;

/// <summary>The console's answer to a join it accepted: who the console is, the key its tokens are signed with, and what it may do on the server.</summary>
/// <param name="Ceiling">The role names of the console's ceiling on the server.</param>
/// <param name="Group">The group the server is in now; null for none.</param>
/// <param name="ConsoleId">The console's id, the issuer of its tokens.</param>
/// <param name="ConsoleName">The console's name.</param>
/// <param name="ConsolePublicKey">The base64url Ed25519 key the console's tokens are signed with.</param>
/// <param name="InstanceId">The server's instance id, as the console recorded it.</param>
/// <param name="GroupKey">The key of the server's group (base64 of 32 bytes), which the server keeps in its own secret store; null when its product keeps no group key.</param>
/// <param name="Listeners">The listen settings of the group's first instance, for a further instance of the group to listen on the same ports; null otherwise.</param>
/// <param name="Link">The link of the server's group with its partner group, when the console made one; null otherwise.</param>
/// <param name="Suite">The server's suite certificate and what it chains to, with the published policy; null when the join sent no certificate request.</param>
/// <param name="ConsoleThumbprint">The SHA-256 of the certificate the console presents on its own listener (64 lower-case hex digits), which the
/// server pins for its other calls to the console.</param>
public sealed record JoinAnswer(string ConsoleId, string ConsoleName, string ConsolePublicKey, string[] Ceiling, string? Group, string InstanceId,
    string? GroupKey = null, Dictionary<string, string[]>? Listeners = null, JsonObject? Link = null, DbDataKit.Trust.SuiteIssued? Suite = null, string? ConsoleThumbprint = null);

/// <summary>The console's callback to the joining server, made before the token is spent.</summary>
public sealed record JoinCallbackRequest(string? JoinId, string? ConsoleId, string? ConsoleThumbprint);

/// <summary>The joining server's answer to the callback: <see cref="Signature"/> is <see cref="JoinProof.Callback"/> signed with its own key.</summary>
public sealed record JoinCallbackAnswer(string? JoinId, string? Signature);

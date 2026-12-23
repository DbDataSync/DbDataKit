using DbDataKit.Build.Execution;

namespace DbDataKit.Build.Commands;

/// <summary>Opens the read side of a login. The command's one way to a connection, so a test can give it a source of its own.</summary>
internal delegate Task<ReadSession> SessionOpener(LoginSettings login, CancellationToken ct);

namespace DbDataKit.Outbound;

/// <summary>A connection of a service that its outbound list leaves out, or whose secret names another address than the one stored with it.</summary>
/// <param name="Connection">The connection's name.</param>
/// <param name="Destination">The address the connection goes to (<c>host:port</c>), when it is known.</param>
/// <param name="Problem">What is wrong, in a sentence.</param>
public sealed record OutboundConnectionProblem(string Connection, string? Destination, string Problem);

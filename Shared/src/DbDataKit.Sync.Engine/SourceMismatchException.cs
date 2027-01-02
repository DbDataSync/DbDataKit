namespace DbDataKit.Sync.Engine;

/// <summary>A source's table does not match its mapping, and the mapping's <c>onMismatch</c> stops the run: the message names the source and what it lacks. The mapping's other sources are not read.</summary>
public sealed class SourceMismatchException(string message, Exception? inner = null) : Exception(message, inner);

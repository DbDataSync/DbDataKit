using Microsoft.AnalysisServices.AdomdClient;

namespace DbDataKit.Semantic.Ssas;

/// <summary>A source of the ODBC proxy that is an Analysis Services database (<c>engine: ssas</c>, <c>access: readonly</c>, the ADOMD.NET connection string).</summary>
public static class SsasSource
{
    public const string Engine = "ssas";
}

/// <summary>What an Analysis Services query returned: the columns and the rows, each row in the order of the columns.</summary>
public sealed record SsasResult(IReadOnlyList<string> Columns, IReadOnlyList<object?[]> Rows);

/// <summary>
/// Runs queries on an Analysis Services database for a host that serves them to others (the ODBC proxy), and says whether the account the connection
/// signs in as can change the database. The proxy serves only a connection whose account cannot.
/// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
/// </summary>
public interface ISsasQueryRunner
{
    /// <summary>Runs <paramref name="text"/>, a query (<see cref="SsasQueryGuard"/> has checked it), and returns at most <paramref name="maxRows"/> rows.</summary>
    Task<SsasResult> RunAsync(string connectionString, string text, TimeSpan? timeout, int maxRows, CancellationToken cancellationToken);

    /// <summary>What the account of the connection may do beyond reading, in words (<c>process</c> or <c>change the database</c>), or null when it may only read.</summary>
    Task<string?> WritePermissionAsync(string connectionString, CancellationToken cancellationToken);
}

/// <summary>
/// The text a host that only reads runs on Analysis Services. An ADOMD command also runs XMLA and TMSL commands that process or change a model, and DMX, MDX
/// and DMV queries; this check accepts a DAX query (<c>EVALUATE</c>, <c>DEFINE</c>), an MDX query (<c>SELECT</c>, <c>WITH</c>, <c>DRILLTHROUGH</c>) and a
/// DMV query (<c>SELECT ... FROM $SYSTEM.</c>), and refuses everything else, XMLA (<c>&lt;</c>) and TMSL (<c>{</c>) among it.
/// </summary>
public static class SsasQueryGuard
{
    public static readonly string[] Starts = ["EVALUATE", "DEFINE", "SELECT", "WITH", "DRILLTHROUGH"];

    /// <summary>Null when the text is a query; otherwise why it is not one.</summary>
    public static string? Refusal(string text)
    {
        var rest = SkipComments(text);
        if (rest.Length == 0) return "the statement is empty";
        if (rest[0] == '<') return "it is an XMLA command, which can process or change a model";
        if (rest[0] == '{') return "it is a TMSL command, which can process or change a model";
        foreach (var keyword in Starts)
            if (rest.StartsWith(keyword, StringComparison.OrdinalIgnoreCase) && (rest.Length == keyword.Length || !(char.IsLetterOrDigit(rest[keyword.Length]) || rest[keyword.Length] == '_')))
                return null;
        var word = new string([.. rest.TakeWhile(char.IsLetter).Take(20)]);
        return $"it starts with '{(word.Length == 0 ? rest[..1] : word)}', and only a DAX, MDX or DMV query is run";
    }

    private static string SkipComments(string text)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (char.IsWhiteSpace(text[i])) i++;
            else if (text.AsSpan(i).StartsWith("//") || text.AsSpan(i).StartsWith("--")) { while (i < text.Length && text[i] is not ('\n' or '\r')) i++; }
            else if (text.AsSpan(i).StartsWith("/*")) { var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal); if (end < 0) return ""; i = end + 2; }
            else break;
        }
        return text[i..];
    }
}

/// <summary>The runner on ADOMD.NET, which runs on Windows only.</summary>
public sealed class AdomdSsasRunner : ISsasQueryRunner
{
    public Task<SsasResult> RunAsync(string connectionString, string text, TimeSpan? timeout, int maxRows, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            using var connection = new AdomdConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = text;
            if (timeout is { } limit) command.CommandTimeout = (int)Math.Ceiling(limit.TotalSeconds);
            using var _ = cancellationToken.Register(() => { try { command.Cancel(); } catch (Exception) { /* the command ended already */ } });
            using var reader = command.ExecuteReader();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetName(i).Trim('[', ']')).ToList();
            var rows = new List<object?[]>();
            while (rows.Count < maxRows && reader.Read())
            {
                var row = new object?[columns.Count];
                for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                rows.Add(row);
            }
            return new SsasResult(columns, rows);
        }, cancellationToken);

    /// <summary>
    /// Asks the server to refresh a table that does not exist, and reads what the account may do from the answer. An account with no right to process
    /// does not see the database to the command at all (<c>database 'x' cannot be found</c>); an account that may process (a role with the process
    /// permission, a database administrator, a server administrator) is told the table is not there. Nothing is processed either way. An answer that is
    /// neither is taken as an account that may do more than read.
    /// </summary>
    public Task<string?> WritePermissionAsync(string connectionString, CancellationToken cancellationToken) =>
        Task.Run<string?>(() =>
        {
            var builder = new AdomdConnectionStringBuilderShim(connectionString);
            if (builder.Catalog is not { Length: > 0 } catalog) return "do something the proxy cannot rule out: the connection names no database (Catalog=)";
            using var connection = new AdomdConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "{\"refresh\":{\"type\":\"full\",\"objects\":[{\"database\":" + System.Text.Json.JsonSerializer.Serialize(catalog) + ",\"table\":\"dbdatakit-write-probe\"}]}}";
            try
            {
                command.ExecuteNonQuery();
                return "process or change the database";
            }
            // message text: Analysis Services says which of these it is in its words
            catch (AdomdException e) when (CannotSeeDatabase(e.Message, catalog)) { return null; }
            catch (AdomdException e) when (e.Message.Contains("cannot be located", StringComparison.OrdinalIgnoreCase)) { return "process or change the database"; }
            catch (AdomdException e) { return "do something the proxy cannot rule out (" + e.Message.Trim() + ")"; }
        }, cancellationToken);

    /// <summary>The words of the server's answer to a command from an account that may not process: the database is not there for it.</summary>
    public static bool CannotSeeDatabase(string message, string catalog) =>
        message.Contains($"database '{catalog}' cannot be found", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The keys of an ADOMD connection string this library reads.</summary>
internal readonly struct AdomdConnectionStringBuilderShim
{
    public AdomdConnectionStringBuilderShim(string connectionString)
    {
        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = part.IndexOf('=');
            if (at <= 0) continue;
            var key = part[..at].Trim();
            if (key.Equals("Catalog", StringComparison.OrdinalIgnoreCase) || key.Equals("Initial Catalog", StringComparison.OrdinalIgnoreCase)) Catalog = part[(at + 1)..].Trim();
        }
    }

    public string? Catalog { get; }
}

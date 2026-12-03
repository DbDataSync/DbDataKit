using System.Text.Json;

namespace DbDataKit.Authoring.Server;

/// <summary>What one of Build's commands came to: its exit code (0 done, 1 findings, 2 used wrongly, 70 the tool failed) and its JSON document (<c>data</c>, <c>diagnostics</c>, <c>messages</c>, <c>errors</c>).</summary>
public sealed record BuildAnswer(int Exit, string Document);

/// <summary>
/// Build's engine as the <c>build</c> kind uses it: the offline commands on a project folder, run in the Workspace's own process. The host that has the engine gives an implementation (the Workspace server does); this library
/// does not reference it, because the engine opens databases and this library is reached by the serving modules. Each call reads no variable of the host's environment, so no login is at hand and nothing reaches a database.
/// A call that writes (create, compile, import, package) writes only into the folders it is given.
/// </summary>
public interface IBuildEngine
{
    /// <summary>Writes the files of the template <paramref name="template"/> (<c>starter</c>) into <paramref name="folder"/>.</summary>
    BuildAnswer Create(string template, string folder);

    /// <summary>Loads and validates the whole project and writes nothing (<c>project show metadata</c>).</summary>
    BuildAnswer Check(string root);

    /// <summary>Validates the project and writes what is compiled from it under <c>rendered/</c> of <paramref name="root"/>.</summary>
    BuildAnswer Compile(string root);

    /// <summary>The text of each file compiled from one model (a path under <c>models/</c>), written nowhere.</summary>
    BuildAnswer Lower(string root, string model);

    /// <summary>Runs <paramref name="models"/> (paths under <c>models/</c>; none for every model) on generated rows.</summary>
    BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit);

    /// <summary>The models, their edges and the lineage of each column; with <paramref name="column"/> (<c>model.column</c>) also that column's, step by step.</summary>
    BuildAnswer Lineage(string root, string? column);

    /// <summary>Writes into <paramref name="root"/> the mapped models the catalog cache <paramref name="cache"/> describes for <paramref name="connection"/> (<paramref name="tables"/> are <c>schema.table</c> patterns; none refreshes the ones the project has).</summary>
    BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache);

    /// <summary>The committed files of the project as the definition package <paramref name="package"/> in <paramref name="folder"/> (<c>package.yaml</c> and <c>files/</c>).</summary>
    BuildAnswer PackageForRunner(string root, string folder, string package);

    /// <summary>The compiled semantic models and the data sources they name, in <paramref name="folder"/> with its <c>gateway.json</c>.</summary>
    BuildAnswer ModelsForGateway(string root, string folder);
}

/// <summary>Reading a <see cref="BuildAnswer"/>.</summary>
public static class BuildAnswers
{
    /// <summary>What the command said went wrong, in a sentence: its <c>errors</c> lines, else its error diagnostics (<c>code: title (found)</c>), else its exit code.</summary>
    public static string Said(BuildAnswer answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer.Document);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
                    && errors.EnumerateArray().Select(e => e.GetString()).Where(e => !string.IsNullOrWhiteSpace(e)).ToList() is { Count: > 0 } lines)
                    return string.Join(" ", lines);
                var found = BuildProjectKind.ReadDiagnostics(root).Where(d => d.IsError).Select(d => $"{d.Code}: {d.Message}").ToList();
                if (found.Count > 0) return string.Join(" ", found);
            }
        }
        catch (JsonException) { /* not a document: the exit code says it */ }
        return $"Build stopped with exit code {answer.Exit}.";
    }
}

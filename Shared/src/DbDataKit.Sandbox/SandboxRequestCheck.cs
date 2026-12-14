using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DbDataKit.Sandbox;

/// <summary>
/// The launcher's checks of a request, made before the container platform is called. A request is refused, with a message that names the field
/// or the folder, when it holds a field outside <see cref="SandboxRequest.Fields"/> (such as <c>network</c>, <c>privileged</c>, <c>image</c>,
/// <c>binds</c>, <c>capAdd</c>, <c>user</c>, <c>env</c> or <c>securityOpt</c>), a field twice, a runtime that is not listed, a folder that is
/// absolute, holds <c>..</c>, <c>:</c> or <c>,</c>, goes through a link or does not exist, a variable with a name that is not a plain name, or a
/// limit over its ceiling.
/// </summary>
public static partial class SandboxRequestCheck
{
    /// <summary>The request when it passes every check, otherwise why it is refused.</summary>
    public static (SandboxRequest? Request, string? Refusal) Check(string requestJson, SandboxLauncherSettings settings) =>
        Check(requestJson, settings, path => CheckFolder(settings.Root, "shared/" + path, path, mustExist: true));

    /// <summary>
    /// The request when it passes every check, otherwise why it is refused; <paramref name="readOnly"/> says why a folder of
    /// <see cref="SandboxRequest.ReadOnly"/> cannot be read by the run, or null, where the shares are not folders under the settings' root (the host
    /// service keeps each share in a volume of its own). A folder's name is checked as a plain relative path before it is asked.
    /// </summary>
    public static (SandboxRequest? Request, string? Refusal) Check(string requestJson, SandboxLauncherSettings settings, Func<string, string?> readOnly)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(requestJson);
        }
        catch (JsonException e)
        {
            return (null, "The request is not JSON: " + e.Message);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "The request is not a JSON object.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in root.EnumerateObject())
            {
                if (!SandboxRequest.Fields.Contains(property.Name, StringComparer.Ordinal))
                    return (null, $"The launcher does not take the field '{property.Name}'; a request may name only {string.Join(", ", SandboxRequest.Fields)}.");
                if (!seen.Add(property.Name)) return (null, $"The field '{property.Name}' is given twice.");
            }
            if (root.TryGetProperty("variables", out var variables) && variables.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var variable in variables.EnumerateObject())
                    if (!names.Add(variable.Name)) return (null, $"The variable '{variable.Name}' is given twice.");
            }
            SandboxRequest? request;
            try
            {
                request = root.Deserialize<SandboxRequest>(SandboxRequest.Json);
            }
            catch (JsonException e)
            {
                return (null, $"The request has a value of the wrong type{(e.Path is { } path ? " at " + path : "")}: {e.Message}");
            }
            return request is null ? (null, "The request is empty.") : (Validate(request, settings, readOnly) is { } why ? (null, why) : (request, null));
        }
    }

    private static string? Validate(SandboxRequest request, SandboxLauncherSettings settings, Func<string, string?> readOnly)
    {
        // the caller's name of the run is a label for logs and the audit; the launcher names the run's folder itself
        if (request.Run is null || !RunName().IsMatch(request.Run))
            return "The field 'run' must be 1 to 64 lower-case letters, digits and hyphens, starting with a letter or a digit.";
        if (request.Runtime is null || !settings.Runtimes.ContainsKey(request.Runtime))
            return $"The runtime '{request.Runtime}' is not one of {string.Join(", ", settings.Runtimes.Keys)}.";
        if (request.Command is not { Count: > 0 } || request.Command.Any(string.IsNullOrEmpty))
            return "The field 'command' must name a program, and none of its parts may be empty.";
        if (request.Command.Any(c => c.Contains('\0')))
            return "The field 'command' holds a NUL character.";
        if (request.MemoryMb < 16 || request.MemoryMb > settings.MaxMemoryMb)
            return $"The field 'memoryMb' must be between 16 and {settings.MaxMemoryMb}.";
        if (!(request.Cpus > 0) || request.Cpus > settings.MaxCpus)
            return string.Create(CultureInfo.InvariantCulture, $"The field 'cpus' must be above 0 and at most {settings.MaxCpus}.");
        var allowance = settings.ContainerRuntime == "runsc" ? settings.GvisorProcessAllowance : 0;
        if (request.Processes < 1 || request.Processes + allowance > settings.MaxProcesses)
            return $"The field 'processes' must be between 1 and {settings.MaxProcesses - allowance}" +
                (allowance > 0 ? $" (the ceiling {settings.MaxProcesses} less the {allowance} the launcher adds for gVisor's own processes)." : ".");
        if (request.TimeoutSeconds < 1 || request.TimeoutSeconds > settings.MaxTimeoutSeconds)
            return $"The field 'timeoutSeconds' must be between 1 and {settings.MaxTimeoutSeconds}.";
        if (CheckVariables(request.Variables, settings) is { } variables) return variables;
        foreach (var path in request.ReadOnly ?? [])
            if ((PathProblem(path) ?? readOnly(path)) is { } why) return why;
        if (request.Relay is { } relay)
        {
            if (settings.RelayProgram is null)
                return $"The launcher on this machine does not take the field 'relay': a run here reaches a socket in its folder at /work/{relay} itself.";
            if (!RelayName().IsMatch(relay))
                return "The field 'relay' must name a socket in the run's folder: 1 to 64 lower-case letters, digits, '.', '-' and '_', starting with a letter or a digit.";
        }
        return null;
    }

    private static string? CheckVariables(IReadOnlyDictionary<string, string>? variables, SandboxLauncherSettings settings)
    {
        if (variables is null) return null;
        if (variables.Count > settings.MaxVariables)
            return $"The field 'variables' sets {variables.Count} variables; the launcher takes at most {settings.MaxVariables}.";
        var bytes = 0;
        foreach (var (name, value) in variables)
        {
            if (!VariableName().IsMatch(name))
                return $"The variable '{name}' must be a plain name: letters, digits and underscores, not starting with a digit.";
            if (value is null) return $"The variable '{name}' has no value.";
            if (value.Contains('\0')) return $"The variable '{name}' holds a NUL character.";
            bytes += Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(value);
        }
        return bytes > settings.MaxVariableBytes
            ? $"The field 'variables' holds {bytes} bytes; the launcher takes at most {settings.MaxVariableBytes}."
            : null;
    }

    /// <summary>Why <paramref name="path"/> cannot be shared under the launcher's <c>shared</c> folder, or null.</summary>
    public static string? CheckSharedPath(string root, string path)
    {
        if (CheckFolder(root, "shared/" + path, path, mustExist: false) is { } why) return why;
        return path.Split('/').Any(s => s.StartsWith('.'))
            ? $"The folder '{path}' must not hold a part that starts with '.'."
            : null;
    }

    // A folder is bound only when it lies under the launcher's root with no link on the way: the container platform follows links when it binds a
    // folder, so a link would bind whatever it points at. Callers cannot write the shared folder or the runs folder itself, so no link can be put
    // there between this check and the bind.
    private static string? CheckFolder(string root, string relative, string shown, bool mustExist)
    {
        if (PathProblem(shown) is { } problem) return problem;
        var segments = relative.Split('/');
        var current = root;
        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget is not null) return $"The folder '{shown}' goes through a link; the launcher binds only real folders.";
            if (!info.Exists && mustExist) return $"The folder '{shown}' does not exist under the launcher's shared folder.";
        }
        return null;
    }

    /// <summary>Why <paramref name="path"/> is not a plain path relative to the shared folder (absolute, or with <c>..</c>, <c>:</c>, <c>,</c> or an empty part), or null.</summary>
    public static string? PathProblem(string path)
    {
        if (string.IsNullOrEmpty(path) || Path.IsPathRooted(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains(':') || path.Contains(',') || path.Contains('\0'))
            return $"The folder '{path}' must be a plain path relative to the launcher's shared folder.";
        return path.Split('/').Any(s => s is "" or "." or "..")
            ? $"The folder '{path}' must not hold '.', '..' or an empty part."
            : null;
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex RunName();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,63}$")]
    private static partial Regex RelayName();

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,127}$")]
    private static partial Regex VariableName();
}

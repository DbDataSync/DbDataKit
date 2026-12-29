namespace DbDataKit.Hosting.Startup;

/// <summary>The folders of a program of the suite that a message names a file in.</summary>
public enum ServiceFolder
{
    /// <summary>Where the program reads its settings: the host service's folder (<c>host.yaml</c>), the sandbox launcher's (<c>sandbox.yaml</c>).</summary>
    Settings,

    /// <summary>Where the program keeps what it writes while it runs: a service's data folder, the sandbox launcher's root.</summary>
    Data,

    /// <summary>Where the program writes its logs and its startup-failure file.</summary>
    Logs,
}

/// <summary>
/// A program of the suite as a message names it: the word a sentence uses and the program a person types, written
/// "the sandbox launcher (<c>dbdatakit-sandbox</c>)".
/// </summary>
/// <param name="Word">What a sentence calls the program: <c>sandbox launcher</c>, <c>host service</c>, <c>Runner</c>.</param>
/// <param name="Program">The program as a person types it: <c>dbdatakit-sandbox</c>.</param>
public sealed record NamedProgram(string Word, string Program)
{
    /// <summary>"the sandbox launcher (`dbdatakit-sandbox`)".</summary>
    public override string ToString() => $"the {Word} (`{Program}`)";
}

/// <summary>
/// How a message a person reads names a file or a folder: by the program that uses it, the server it runs on and its path in that program's own
/// folder, never by an absolute path. Inside a container or a mount, an absolute path is a path the reader does not find the file at; the program,
/// the folder and the server tell them where to look on the machine they manage.
/// <code>
/// ServicePaths.FileIn("sandbox.yaml", ServiceFolder.Settings, ServicePaths.SandboxLauncher, "runner-01")
///   == "`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`"
/// </code>
/// <c>scripts/check_message_paths.py</c> refuses a message of product code that holds an absolute path.
/// Design: docs/error-handling.md#a-message-names-a-file-by-its-service
/// </summary>
public static class ServicePaths
{
    /// <summary>The host service's program, as a person types it on the machine.</summary>
    public const string HostProgram = "dbdatakit";

    /// <summary>The sandbox launcher's program, as a person types it, and the name of its service.</summary>
    public const string SandboxLauncherProgram = "dbdatakit-sandbox";

    /// <summary>The host service, which runs the suite's containers on a machine.</summary>
    public static NamedProgram HostService { get; } = new("host service", HostProgram);

    /// <summary>The sandbox launcher, which starts a container for each run of author code.</summary>
    public static NamedProgram SandboxLauncher { get; } = new("sandbox launcher", SandboxLauncherProgram);

    /// <summary>One of the suite's services: "the Runner (`dbdatakit-runner`)".</summary>
    public static NamedProgram Of(SuiteService service) => new(service.Word, service.Program);

    /// <summary>
    /// The variable the host service sets in each service container to the name of the machine the container runs on. A container's own host name is
    /// the service's name, so without it a service could not say which machine a file is on.
    /// </summary>
    public const string MachineVariable = "DBDATAKIT_HOST_MACHINE";

    /// <summary>
    /// The name of the machine this process runs on: in a service container, the one the host service gives in <see cref="MachineVariable"/>;
    /// otherwise the process's own host name.
    /// </summary>
    public static string ThisMachine =>
        (Environment.GetEnvironmentVariable(MachineVariable) is { Length: > 0 } machine ? machine : Environment.MachineName).ToLowerInvariant();

    /// <summary>What a sentence calls <paramref name="folder"/>: <c>settings folder</c>.</summary>
    public static string WordOf(ServiceFolder folder) => folder switch
    {
        ServiceFolder.Settings => "settings folder",
        ServiceFolder.Data => "data folder",
        ServiceFolder.Logs => "logs folder",
        _ => throw new ArgumentOutOfRangeException(nameof(folder), folder, "not a folder a message names"),
    };

    /// <summary>"the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`"; with no <paramref name="server"/>, the server is left out.</summary>
    public static string FolderOf(ServiceFolder folder, NamedProgram program, string? server = null) =>
        $"the {WordOf(folder)} of {program}" + (string.IsNullOrEmpty(server) ? "" : $" on `{server}`");

    /// <summary>
    /// "`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`". <paramref name="relativePath"/> is the
    /// path in that folder, written with <c>/</c> on every platform.
    /// </summary>
    public static string FileIn(string relativePath, ServiceFolder folder, NamedProgram program, string? server = null)
    {
        if (Path.IsPathRooted(relativePath))
            throw new ArgumentException($"A message names a file by its path in its program's folder, and '{Path.GetFileName(relativePath)}' was given with the whole path.", nameof(relativePath));
        return $"`{relativePath.Replace('\\', '/')}` in {FolderOf(folder, program, server)}";
    }

    /// <summary>
    /// A file the program found at <paramref name="path"/>: in <paramref name="folderPath"/>, the program's <paramref name="folder"/>, it is named by
    /// <see cref="FileIn"/>; anywhere else a person chose it (a <c>--settings</c> they typed), and it is named as given.
    /// </summary>
    public static string Describe(string path, string folderPath, ServiceFolder folder, NamedProgram program, string? server = null)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var relative = Path.GetRelativePath(folderPath, path);
        var inside = !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, comparison)
                     && !relative.StartsWith("../", comparison);
        if (relative == ".") return FolderOf(folder, program, server);
        return inside ? FileIn(relative, folder, program, server) : $"`{path}`";
    }
}

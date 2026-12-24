using DbDataKit.Scripting;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Scripting.Abstractions;

namespace DbDataKit.Sync.Scripting;

/// <summary>
/// Compiles a script (<c>config/scripts/&lt;name&gt;.csx</c>) with the shared compiler of <c>DbDataKit.Scripting</c>. A script may <c>#r "nuget: Id, 1.2.3"</c> packages (exact versions), <c>#load</c> other scripts of the
/// configuration repository's scripts folder, and ends with an expression that is the slot's implementation (<c>new MyTransform()</c>). It is compiled against the allow-listed framework assemblies, the contracts a script implements and its own
/// packages, and it runs in a collectible load context of its own, so replacing a script does not leak an assembly for the life of the process.
/// <para>
/// **The allow-list and the syntax guard are a guardrail, not a security boundary, and must not be described as one.** Reflection defeats them, and .NET has had no in-process code-trust mechanism since CAS was removed. The security decision (the
/// risk is accepted and gated by permissions) is recorded in architecture/planning/done/csharp-scripting-host.md. Keeping an assembly out works for <c>System.Net.Http</c> and <c>System.Diagnostics.Process</c>, which have their own; it does nothing
/// about <c>System.IO.File</c> or <c>System.Environment</c>, which live in <c>System.Private.CoreLib</c> next to <c>string</c>, and <see cref="ScriptSyntaxGuard"/> covers that gap as a lint.
/// </para>
/// </summary>
/// <param name="httpHandler">Makes the handler a package download goes through: a server's outbound gate's, so a download follows its outbound list; null: NuGet's own.</param>
/// <param name="offline">Take packages only from the cache's package store and ask no source: a script's test in the sandbox, whose packages the server fetched first (<see cref="FetchPackages"/>).</param>
public sealed class ScriptCompiler(ScriptCacheDirectory cache, string? scriptsDirectory = null, string? packageSource = null, Func<HttpMessageHandler>? httpHandler = null, bool offline = false)
{
    private static readonly string[] AllowedAssemblies =
    [
        "System.Runtime",
        "System.Private.CoreLib",
        "System.Linq",
        "System.Collections",
        "System.Text.RegularExpressions",
        "System.Globalization",
        "netstandard",
    ];

    private static readonly string[] Imports =
    [
        "System", "System.Linq", "System.Collections.Generic", "System.Threading", "System.Threading.Tasks",
        "DbDataKit.Sync.Core.Config", "DbDataKit.Sync.Scripting.Abstractions", "DbDataKit.Sync.Drivers.Abstractions", "DbDataKit.Dialect",
    ];

    public ScriptCompilation Compile(ScriptDefinition script)
    {
        if (string.IsNullOrWhiteSpace(script.Code))
            return ScriptCompilation.Failed([new ScriptDiagnostic(0, 0, $"Script '{script.Manifest.Name}' has no code.")]);

        // A SQL hook has no code to compile — ScriptHost never routes one here (see HookExecution), so reaching this with Language=Sql is a caller error, not a config problem.
        if (script.Manifest.Language != ScriptLanguage.CSharp)
            throw new InvalidOperationException(
                $"Script '{script.Manifest.Name}' is not a C# script and cannot be compiled — ScriptCompiler.Compile is only for ScriptLanguage.CSharp scripts.");

        // a script written for the namespaces Sync's libraries had before: each old using is named with the one that replaces it
        if (RenamedNamespaces.Find(script.Code) is { Count: > 0 } renamed)
            return ScriptCompilation.Failed([.. renamed.Select(u => new ScriptDiagnostic(u.Line, 1, u.ToString()))]);

        IReadOnlyList<PackageRequest> requests;
        string source;
        try { (requests, source) = ScriptDirectives.Extract(script.Code, exactOnly: true); }
        catch (ScriptDirectiveException ex) { return ScriptCompilation.Failed([new ScriptDiagnostic(ex.Line, 1, ex.Message)]); }

        Closure closure;
        string? packageLock;
        try { (closure, packageLock) = ResolvePackages(script.Manifest.Name, requests); }
        catch (Exception ex) when (ex is PackageResolutionException or PackageIntegrityException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return ScriptCompilation.Failed([new ScriptDiagnostic(0, 0, $"The packages of script '{script.Manifest.Name}' could not be resolved: {ex.Message}")]);
        }

        var compiler = new CsxCompiler(new CsxCompilerOptions
        {
            CacheDirectory = Path.Combine(cache.Root, "csx"),
            LoadRoot = scriptsDirectory,
            HostReferences = [typeof(ISqlColumnExpression).Assembly.Location, typeof(DbDataKit.Sync.Drivers.Abstractions.ColumnMetadata).Assembly.Location, typeof(ColumnMapping).Assembly.Location,
                typeof(DbDataKit.Dialect.CanonicalType).Assembly.Location],
            Imports = Imports,
            AllowedFrameworkAssembly = name => AllowedAssemblies.Contains(name, StringComparer.OrdinalIgnoreCase),
        });
        // Before Roslyn emits anything, because the reference set cannot express the namespace lint on its own — the guard runs inside the shared compiler.
        var name = scriptsDirectory is null ? script.Manifest.Name + ".csx" : Path.Combine(scriptsDirectory, script.Manifest.Name + ".csx");
        var compiled = compiler.Compile(source, name, closure);
        if (!compiled.Success)
            return ScriptCompilation.Failed(compiled.Diagnostics.Where(d => d.IsError).Select(d => new ScriptDiagnostic(d.Line, d.Column, d.Message)).ToList());

        return Load(compiled.Image!, closure, script, packageLock);
    }

    /// <summary>
    /// Downloads the packages a script names (<c>#r "nuget: ..."</c>) into the cache's package store, checked against the script's lock file, and compiles and runs nothing: a server does this before the script's test
    /// runs in the sandbox, which has no network. Null when every package is in the store; otherwise why not, in the words a compile would give.
    /// </summary>
    public string? FetchPackages(ScriptDefinition script)
    {
        if (script.Manifest.Language != ScriptLanguage.CSharp || string.IsNullOrWhiteSpace(script.Code)) return null;
        IReadOnlyList<PackageRequest> requests;
        try { (requests, _) = ScriptDirectives.Extract(script.Code, exactOnly: true); }
        catch (ScriptDirectiveException ex) { return ex.Message; }

        try { ResolvePackages(script.Manifest.Name, requests); return null; }
        catch (Exception ex) when (ex is PackageResolutionException or PackageIntegrityException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return $"The packages of script '{script.Manifest.Name}' could not be resolved: {ex.Message}";
        }
    }

    private ScriptCompilation Load(byte[] image, Closure closure, ScriptDefinition script, string? packageLock)
    {
        var hash = ScriptConfig.ComputeHash(script.Code);
        // Collectible, so replacing a script does not leak an assembly for the life of the process. In the TaskRunner that hardly matters — the process is per run — but the API is long-lived and compiles on every save.
        var context = new ClosureLoadContext($"script:{script.Manifest.Name}:{hash[..8]}", closure,
            shared: n => System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies.Any(a => a.GetName().Name == n));
        try
        {
            return ScriptCompilation.Succeeded(context, CsxCompiler.Load(image, context), hash, packageLock);
        }
        catch (Exception ex)
        {
            context.Unload();
            return ScriptCompilation.Failed([new ScriptDiagnostic(0, 0, $"Could not load the compiled script: {ex.Message}")]);
        }
    }

    // exact versions that are in the package store need no network; a script's packages are fetched when it is first validated (saved or previewed), and a run finds them there.
    // The hashes are pinned in scripts/<name>.lock beside the script (S12): a package whose bytes differ from an existing lock file is refused naming the file. Resolving only READS the lock file: what the pins
    // should be after this resolution is returned as text (ScriptCompilation.PackageLock) and ConfigRepository.SaveScript writes it when the script is saved, so validating or previewing a script that is never saved
    // leaves no file in the configuration repository's working tree. A compiler with no scripts folder (a test, a preview of an unsaved script with no repository) has no lock file to check and trusts the first download.
    private (Closure Closure, string? PackageLock) ResolvePackages(string scriptName, IReadOnlyList<PackageRequest> requests)
    {
        if (requests.Count == 0) return (new Closure(), null);
        var lockPath = scriptsDirectory is null ? null : Path.Combine(scriptsDirectory, scriptName + ScriptConfig.LockExtension);
        var pins = lockPath is null ? new LockFile() : LockFile.Read(lockPath, $"{Path.GetFileName(scriptsDirectory!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}/{scriptName}{ScriptConfig.LockExtension}");
        var options = new PackageResolverOptions
        {
            Store = new PackageStore(Path.Combine(cache.Root, "packages")),
            Sources = [new PackageSource(packageSource ?? "https://api.nuget.org/v3/index.json")],
            HostProvides = n => Platform.FrameworkAssemblies().ContainsKey(n),
            Lock = pins,
            HttpHandler = httpHandler,
            Offline = offline,
        };
        using var resolver = new PackageResolver(options);
        var closure = resolver.ResolveAsync(requests).GetAwaiter().GetResult();
        pins.Replace(closure.Packages);
        return (closure, pins.ToJson());
    }
}

public sealed record ScriptDiagnostic(int Line, int Column, string Message)
{
    public override string ToString() => Line > 0 ? $"({Line},{Column}): {Message}" : Message;
}

public sealed class ScriptCompilation
{
    private ScriptCompilation(ClosureLoadContext? context, LoadedCsx? script, string? hash, IReadOnlyList<ScriptDiagnostic> diagnostics, string? packageLock = null)
    {
        PackageLock = packageLock;
        LoadContext = context;
        Script = script;
        Hash = hash;
        Diagnostics = diagnostics;
    }

    public ClosureLoadContext? LoadContext { get; }
    public LoadedCsx? Script { get; }
    public string? Hash { get; }
    public IReadOnlyList<ScriptDiagnostic> Diagnostics { get; }

    /// <summary>
    /// The content of <c>scripts/&lt;name&gt;.lock</c> as it should be once the script is saved (the hashes of the packages this compilation resolved), or null when the script names no packages. Nothing writes it
    /// but <c>ConfigRepository.SaveScript</c>, so a script that is only validated leaves no file behind.
    /// </summary>
    public string? PackageLock { get; }

    public bool Success => Script is not null;

    public static ScriptCompilation Succeeded(ClosureLoadContext context, LoadedCsx script, string hash, string? packageLock = null) => new(context, script, hash, [], packageLock);

    public static ScriptCompilation Failed(IReadOnlyList<ScriptDiagnostic> diagnostics) => new(null, null, null, diagnostics);

    /// <summary>Runs the script, which builds the implementation its slot requires: a new instance each time, cast to the contract.</summary>
    public T CreateInstance<T>(string scriptName) where T : class
    {
        if (Script is null)
            throw new ScriptExecutionException($"Script '{scriptName}' did not compile: {string.Join("; ", Diagnostics)}");

        object? result;
        try { result = Script.RunAsync().GetAwaiter().GetResult(); }
        catch (Exception ex) { throw new ScriptExecutionException($"Script '{scriptName}' failed while it was being built: {ex.GetBaseException().Message}", ex); }

        return result switch
        {
            T instance => instance,
            null => throw new ScriptExecutionException($"Script '{scriptName}' ends with no value: end it with an expression that is the {typeof(T).Name} and no semicolon after it, for example `new MyScript()` (a final `;` makes it a statement with no value)."),
            _ => throw new ScriptExecutionException($"Script '{scriptName}' ends with a {result.GetType().Name}, which does not implement {typeof(T).Name}."),
        };
    }
}

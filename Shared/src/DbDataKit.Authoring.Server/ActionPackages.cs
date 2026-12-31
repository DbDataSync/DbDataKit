using DbDataKit.Actions;
using DbDataKit.Scripting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The packages of an action's C# body, through the pin and lock path a Sync script uses (<see cref="PinnedPackages"/>): exact versions only, downloaded from <paramref name="source"/> through the server's outbound
/// list, and compared with the draft's <c>.lock</c> file when it has one. The store they are downloaded into lasts one call.
/// </summary>
/// <param name="source">Where packages come from; null: nuget.org.</param>
/// <param name="handler">Makes the handler a download goes through: the server's outbound gate's; null: NuGet's own.</param>
/// <param name="log">Where a resolve that failed is kept with its exception: the problem returned to the person holds only its message.</param>
public sealed class ActionPackages(string? source = null, Func<HttpMessageHandler>? handler = null, ILogger? log = null) : IActionPackages
{
    public (bool NamesPackages, string? Problem) Read(string code)
    {
        try { return (ScriptDirectives.Extract(code, exactOnly: true).Packages.Count > 0, null); }
        // recovery: a directive that cannot be used is a finding of the check, in the words it gives
        catch (ScriptDirectiveException ex) { return (false, ex.Message); }
    }

    public (string? Lock, string? Problem) Pin(string code, string lockFile, string lockName)
    {
        IReadOnlyList<PackageRequest> requests;
        try { (requests, _) = ScriptDirectives.Extract(code, exactOnly: true); }
        // recovery: the build fails with what is wrong with the directive
        catch (ScriptDirectiveException ex) { return (null, ex.Message); }
        if (requests.Count == 0) return (null, null);

        var store = Directory.CreateTempSubdirectory("dbdatakit-action-packages-").FullName;
        try { return (PinnedPackages.Resolve(requests, lockFile, lockName, new PinnedPackageSettings(store, source, handler)).Lock, null); }
        // recovery: the build fails with why the packages could not be resolved
        catch (Exception ex) when (ex is PackageResolutionException or PackageIntegrityException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            log?.LogWarning(ex, "The packages of an action could not be resolved ({Lock}): {Message}", lockName, ex.Message);
            return (null, $"The packages could not be resolved: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(store, recursive: true); }
            // recovery: a temporary folder that could not be removed is left to the system
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log?.LogWarning(ex, "The temporary folder of an action's packages could not be removed: {Message}", ex.Message);
            }
        }
    }
}

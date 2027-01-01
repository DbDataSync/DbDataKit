using DbDataKit.Connections;
using DbDataKit.Dialect;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.ArrowFlightSql;
using DbDataKit.Sync.Drivers.Descriptor;
using DbDataKit.Sync.Drivers.DuckDb;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Drivers.MySql;
using DbDataKit.Sync.Drivers.Oracle;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Scripting;

namespace DbDataKit.Sync.Engine;

/// <summary>What an engine process runs on: the config it reads, the drivers and libraries it opens connections through, and the script host.</summary>
internal sealed record EngineServices(ConfigRepository Config, DriverRegistry Drivers, LibraryRegistry Libraries, ScriptHost Scripts);

/// <summary>
/// The composition both ways of starting the engine share (plan 28c E03): the drain a runner starts (<see cref="Runner.DrainJob"/>) and the other jobs of the runtime package. Drivers, libraries and scripts are
/// composed the same way whoever starts the process; what differs is where state comes from (loopback to the API, or the runner's protocol) and where the engine may write (the script cache).
/// </summary>
internal static class EngineComposition
{
    public static EngineServices Compose(ConfigRepository configRepository, string repoRoot, ScriptCacheDirectory scriptCache)
    {
        // The cache is what makes scripting affordable here: this process is spawned per run, so without it
        // every pass would start a compiler before compiling anything of ours.
        var scriptHost = new ScriptHost(configRepository, new ScriptCompiler(scriptCache, configRepository.ScriptsDirectory));

        // Loaded before DriverRegistry for the same reason the API loads it first: a descriptor or compiled
        // descriptor or plugin driver resolves its library through this. The worker is a separate
        // process (a second composition root), so it repeats this rather than sharing the
        // API's in-memory registry.
        var libraryRegistry = new LibraryRegistry(repoRoot).LoadAll();

        // A driver's failure is shown as its classified message; the driver's own text goes to the log only.
        var failureMappers = new Dictionary<EngineId, IFailureMapper>
        {
            [EngineId.SqlServer] = MsSqlDriver.FailureMapper,
            [EngineId.Postgres] = PostgresDriver.FailureMapper,
            [EngineId.MySql] = MySqlDriver.FailureMapper,
            [EngineId.Oracle] = OracleDriver.FailureMapper,
        };
        foreach (var id in DriverIds.ArrowFlightSqlVariants)
            failureMappers[DriverFailures.EngineFor(id)] = new DbDataKit.Connections.FlightSql.FlightSqlFailureMapper();
        DriverFailures.Configure(failureMappers);

        var driverRegistry = new DriverRegistry();
        RegisterBuiltInDrivers(driverRegistry, scriptHost);
        DriverLoader.LoadDescriptorDrivers(repoRoot, libraryRegistry, driverRegistry);
        DriverLoader.LoadCompiledDrivers(repoRoot, driverRegistry, cacheRoot: Path.Combine(scriptCache.Root, "drivers"));

        return new EngineServices(configRepository, driverRegistry, libraryRegistry, scriptHost);
    }

    /// <summary>
    /// The built-in drivers, as every run registers them. What they register is what <see cref="BuiltInDriverCapabilities"/> says a screen may
    /// offer, and a test holds the two equal. The scripted reader is composed here rather than inside a driver, because it needs the script host
    /// and a driver must not depend on Roslyn.
    /// </summary>
    internal static void RegisterBuiltInDrivers(DriverRegistry driverRegistry, ScriptHost scriptHost)
    {
        driverRegistry.RegisterWithScripting(new MsSqlDriver(), scriptHost);
        driverRegistry.RegisterWithScripting(new PostgresDriver(), scriptHost);
        driverRegistry.RegisterWithScripting(new MySqlDriver(), scriptHost);
        driverRegistry.RegisterWithScripting(new OracleDriver(), scriptHost);
        driverRegistry.RegisterWithScripting(new DuckDbDriver(), scriptHost);
        // One driver per SQL dialect; like DuckDb they name a dialect but supply no catalog, so they get no ScriptedQuery reader out of the
        // same call.
        foreach (var flightSqlDriver in ArrowFlightSqlDriver.CreateAll())
            driverRegistry.RegisterWithScripting(flightSqlDriver, scriptHost);
        driverRegistry.RegisterWithScripting(new OdbcProxyDriver(), scriptHost);
    }
}

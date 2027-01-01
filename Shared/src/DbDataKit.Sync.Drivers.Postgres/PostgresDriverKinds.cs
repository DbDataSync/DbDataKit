using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Drivers.Postgres;

/// <summary>
/// The Kinds this driver defines, and the generic ones it re-exports.
/// <para>
/// There was no such class until the COPY staging provider, because until then this driver defined nothing of its
/// own — every reader, staging provider and writer it registers is <c>DbDataKit.Sync.Drivers.Generic</c>'s,
/// driven by <c>PostgresDialect</c>. <see cref="CopyStaging"/> is the first exception, and it is one
/// because <c>COPY … FROM STDIN (FORMAT BINARY)</c> is a protocol rather than a statement: there is no
/// dialect hook that could have expressed it.
/// </para>
/// </summary>
public static class PostgresDriverKinds
{
    /// <summary>
    /// Binary <c>COPY</c> staging. Prefixed, per the naming rule: this is one engine's
    /// mechanism rather than a strategy every driver could offer.
    /// </summary>
    public const string CopyStaging = BuiltInDriverKinds.PgCopyStaging;

    /// <summary>
    /// Logical decoding through a replication slot. Prefixed for the same reason
    /// <see cref="CopyStaging"/> is: it is one engine's mechanism, not a strategy every driver could
    /// offer.
    /// </summary>
    public const string LogicalSlot = BuiltInDriverKinds.PgLogicalSlot;

    /// <summary>Re-exported from <see cref="GenericDriverKinds"/>: batched multi-row <c>INSERT</c>
    /// staging is engine-neutral, and it stays registered as the fallback for an instance that will
    /// not permit <c>COPY</c> or a column <see cref="CopyStaging"/> cannot write in binary.</summary>
    public const string StagingTable = GenericDriverKinds.StagingTable;
}

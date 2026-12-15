using System.Reflection;
using Apache.Arrow.Compression;
using Apache.Arrow.Flight;
using Apache.Arrow.Ipc;

namespace DbDataKit.Connections.FlightSql;

/// <summary>
/// Apache.Arrow.Flight 23.0.0 reads result streams without a decompression codec factory, so batches using Arrow data compression
/// fail to decode. This installs the factory on the reader after the call is created. It relies on private members and
/// degrades to a clear error (not silent corruption) if a package update moves them.
/// </summary>
public static class FlightIpcDecompression
{
    private static readonly ICompressionCodecFactory Factory = new CompressionCodecFactory();

    private static readonly FieldInfo? ImplementationField =
        typeof(FlightRecordBatchStreamReader).GetField("_arrowReaderImplementation", BindingFlags.NonPublic | BindingFlags.Instance);

    private static readonly FieldInfo? FactoryField =
        typeof(ArrowStreamReader).Assembly.GetType("Apache.Arrow.Ipc.ArrowReaderImplementation")
            ?.GetField("_compressionCodecFactory", BindingFlags.NonPublic | BindingFlags.Instance);

    public static bool IsSupported => ImplementationField is not null && FactoryField is not null;

    public static void Enable(FlightRecordBatchStreamReader reader)
    {
        if (!IsSupported)
            throw new NotSupportedException("This Apache.Arrow.Flight version does not allow enabling Arrow data decompression.");
        object implementation = ImplementationField!.GetValue(reader)
            ?? throw new InvalidOperationException("The Flight reader has no implementation to configure.");
        FactoryField!.SetValue(implementation, Factory);
    }
}

using System.Formats.Cbor;

namespace PolyType.Examples.CborSerializer;

internal static class CborWriterPool
{
    private const int MaxCachedWriterBytes = 1024 * 1024;

    [ThreadStatic]
    private static CborWriter? t_writer;

    public static CborWriter Rent()
    {
        CborWriter? writer = t_writer;
        t_writer = null;
        return writer ?? new(CborConformanceMode.Lax, convertIndefiniteLengthEncodings: false,
            allowMultipleRootLevelValues: false);
    }

    public static void Return(CborWriter writer)
    {
        if (writer.BytesWritten <= MaxCachedWriterBytes)
        {
            writer.Reset();
            t_writer = writer;
        }
    }
}

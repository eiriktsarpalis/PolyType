using System.Formats.Cbor;

namespace PolyType.Examples.CborSerializer;

internal static class CborReaderPool
{
    [ThreadStatic]
    private static CborReader? t_reader;

    public static CborReader Rent(ReadOnlyMemory<byte> encoding)
    {
        CborReader? reader = t_reader;
        if (reader is null)
        {
            return new(encoding, CborConformanceMode.Lax);
        }

        t_reader = null;
        reader.Reset(encoding);
        return reader;
    }

    public static void Return(CborReader reader)
    {
        reader.Reset(ReadOnlyMemory<byte>.Empty);
        t_reader = reader;
    }
}

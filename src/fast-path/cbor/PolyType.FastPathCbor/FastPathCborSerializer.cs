using PolyType.Examples.CborSerializer;
using System.Formats.Cbor;

namespace PolyType.FastPathCbor;

/// <summary>Provides convenience APIs for generated CBOR contracts.</summary>
public static class FastPathCborSerializer
{
    /// <summary>Encodes a value using its generated contract.</summary>
    public static byte[] Serialize<T>(T? value) where T : ICborSerializable<T> =>
        Serialize<T, T>(value);

    /// <summary>Encodes a value using an explicit witness.</summary>
    public static byte[] Serialize<T, TWitness>(T? value) where TWitness : ICborSerializable<T>
    {
        CborWriter writer = CborWriterPool.Rent();
        try
        {
            TWitness.Write(writer, value);
            return writer.Encode();
        }
        finally
        {
            CborWriterPool.Return(writer);
        }
    }

    /// <summary>Writes a value to an existing writer using an explicit witness.</summary>
    public static void Serialize<T, TWitness>(CborWriter writer, T? value) where TWitness : ICborSerializable<T> =>
        TWitness.Write(writer, value);

    /// <summary>Decodes exactly one value using its generated contract.</summary>
    public static T? Deserialize<T>(ReadOnlyMemory<byte> encoding) where T : ICborSerializable<T> =>
        Deserialize<T, T>(encoding);

    /// <summary>Decodes exactly one value using an explicit witness.</summary>
    public static T? Deserialize<T, TWitness>(ReadOnlyMemory<byte> encoding) where TWitness : ICborSerializable<T>
    {
        CborReader reader = CborReaderPool.Rent(encoding);
        try
        {
            T? result = TWitness.Read(reader);
            if (reader.BytesRemaining != 0)
            {
                throw new CborContentException("Trailing CBOR data.");
            }

            return result;
        }
        finally
        {
            CborReaderPool.Return(reader);
        }
    }

    /// <summary>Reads one value from an existing reader using an explicit witness.</summary>
    public static T? Deserialize<T, TWitness>(CborReader reader) where TWitness : ICborSerializable<T> =>
        TWitness.Read(reader);
}

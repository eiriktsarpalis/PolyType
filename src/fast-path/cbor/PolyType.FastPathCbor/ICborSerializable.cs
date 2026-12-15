using System.Formats.Cbor;

namespace PolyType.FastPathCbor;

/// <summary>Defines statically dispatched CBOR serialization for a closed type.</summary>
/// <typeparam name="T">The serialized type.</typeparam>
public interface ICborSerializable<T>
{
    /// <summary>Writes one value to the writer.</summary>
    static abstract void Write(CborWriter writer, T? value);

    /// <summary>Reads one value from the reader.</summary>
    static abstract T? Read(CborReader reader);
}

using System.ComponentModel;
using System.Formats.Cbor;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace PolyType.FastPathCbor;

/// <summary>Support operations used by generated CBOR code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class SerializationHelpers
{
    private const string DateTimeFormat = "yyyy-MM-ddTHH:mm:ss.FFFFFFFK";
    private const int MaxStackDateTimeChars = 64;

    /// <summary>Consumes and validates the expected semantic tag.</summary>
    public static void EnsureTag(CborReader reader, CborTag expected)
    {
        if (reader.ReadTag() != expected)
        {
            throw new CborContentException($"Expected CBOR tag {expected}.");
        }
    }

    /// <summary>Determines whether another map entry follows, avoiding a state peek for definite-length maps.</summary>
    /// <param name="reader">The reader positioned inside a map.</param>
    /// <param name="remaining">The remaining definite entry count, or a negative value for indefinite-length maps.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasNextMapEntry(CborReader reader, ref int remaining)
    {
        if (remaining > 0)
        {
            remaining--;
            return true;
        }

        return remaining < 0 && reader.PeekState() is not CborReaderState.EndMap;
    }

    /// <summary>Determines whether another array element follows, avoiding a state peek for definite-length arrays.</summary>
    /// <param name="reader">The reader positioned inside an array.</param>
    /// <param name="remaining">The remaining definite element count, or a negative value for indefinite-length arrays.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool HasNextArrayElement(CborReader reader, ref int remaining)
    {
        if (remaining > 0)
        {
            remaining--;
            return true;
        }

        return remaining < 0 && reader.PeekState() is not CborReaderState.EndArray;
    }

    /// <summary>Reads a text-string map key as UTF-8 without allocating for definite-length keys.</summary>
    public static ReadOnlySpan<byte> ReadPropertyName(CborReader reader)
    {
        try
        {
            return reader.ReadDefiniteLengthTextStringBytes().Span;
        }
        catch (InvalidOperationException) when (reader.PeekState() is CborReaderState.StartIndefiniteLengthTextString)
        {
            return Encoding.UTF8.GetBytes(reader.ReadTextString());
        }
    }

    /// <summary>Writes a tagged RFC 3339 date/time string without allocating an intermediate string.</summary>
    public static void WriteDateTime(CborWriter writer, DateTime value)
    {
        writer.WriteTag(CborTag.DateTimeString);
        Span<char> buffer = stackalloc char[MaxStackDateTimeChars];
        if (value.TryFormat(buffer, out int written, DateTimeFormat, CultureInfo.InvariantCulture))
        {
            writer.WriteTextString(buffer[..written]);
        }
        else
        {
            writer.WriteTextString(value.ToString(DateTimeFormat, CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Reads a tagged RFC 3339 date/time string without allocating an intermediate string.</summary>
    public static DateTime ReadDateTime(CborReader reader)
    {
        EnsureTag(reader, CborTag.DateTimeString);
        Span<char> buffer = stackalloc char[MaxStackDateTimeChars];
        return reader.TryReadTextString(buffer, out int written)
            ? DateTime.ParseExact(buffer[..written], DateTimeFormat, CultureInfo.InvariantCulture)
            : DateTime.ParseExact(reader.ReadTextString(), DateTimeFormat, CultureInfo.InvariantCulture);
    }
}

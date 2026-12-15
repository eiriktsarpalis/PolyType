using MessagePack;
using SerializerFoundation;
using System.Runtime.CompilerServices;

namespace PolyType.MessagePackHelpers;

internal static class MessagePackTokens
{
    public const int MaxDepth = 100;

    public static int Descend(int depth)
    {
        if (depth >= MaxDepth)
        {
            ThrowMaxDepthExceeded();
        }

        return depth + 1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowMaxDepthExceeded() =>
            throw new MessagePackSerializationException("Maximum MessagePack nesting depth exceeded.");
    }

    public static ReadOnlySpan<byte> ReadKey(ref ReadOnlySpanReadBuffer reader)
    {
        if (MessagePackPrimitives.TryReadStringSpan(reader.GetUnreadSpan(), out ReadOnlySpan<byte> key, out int size) != DecodeResult.Success)
        {
            ThrowInvalidKey();
        }

        reader.Advance(size);
        return key;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidKey() =>
            throw new MessagePackSerializationException("Expected a complete MessagePack string key.");
    }

    public static int ReadArrayCount(ref ReadOnlySpanReadBuffer reader)
    {
        int count = reader.ReadArrayHeader();
        return ValidateCount(count, reader.BytesRemaining);
    }

    public static int ReadMapCount(ref ReadOnlySpanReadBuffer reader)
    {
        int count = reader.ReadMapHeader();
        return ValidateCount(count, reader.BytesRemaining / 2);
    }

    public static void CheckEnd(ref ReadOnlySpanReadBuffer reader)
    {
        if (reader.BytesRemaining != 0)
        {
            ThrowTrailingData();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowTrailingData() =>
            throw new MessagePackSerializationException("Unexpected data after the MessagePack value.");
    }

    private static int ValidateCount(int count, long maximum)
    {
        if (count < 0 || count > maximum)
        {
            ThrowInvalidCount();
        }

        return count;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowInvalidCount() =>
            throw new MessagePackSerializationException("Collection count exceeds the remaining MessagePack data.");
    }
}

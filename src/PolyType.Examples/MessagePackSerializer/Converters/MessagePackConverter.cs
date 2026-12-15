using PolyType.MessagePackHelpers;
using SerializerFoundation;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace PolyType.Examples.MessagePackSerializer;

/// <summary>A reusable typed MessagePack serializer and deserializer.</summary>
public abstract class MessagePackConverter<T>
{
    private const int SerializeScratchSize = 1024;

    internal MessagePackConverter() { }

    internal abstract void Write(ref ArrayPoolListWriteBuffer writer, T value, int depth);

    internal abstract T Read(ref ReadOnlySpanReadBuffer reader, int depth);

    /// <summary>Serializes a value to a new byte array.</summary>
    [SkipLocalsInit]
    public byte[] Serialize(T value)
    {
        unsafe
        {
            // The writer only exposes bytes it has written, so the scratch buffer need not be zeroed.
            Span<byte> scratch = stackalloc byte[SerializeScratchSize];
            var writer = new ArrayPoolListWriteBuffer(scratch);
            try
            {
                Write(ref writer, value, 0);
                return writer.ToArray();
            }
            finally
            {
                writer.Dispose();
            }
        }
    }

    /// <summary>Serializes a value into the supplied buffer.</summary>
    /// <remarks>The value is staged in a pooled buffer and copied to <paramref name="output"/> once complete.</remarks>
    [SkipLocalsInit]
    public void Serialize(IBufferWriter<byte> output, T value)
    {
        unsafe
        {
            Span<byte> scratch = stackalloc byte[SerializeScratchSize];
            var writer = new ArrayPoolListWriteBuffer(scratch);
            try
            {
                Write(ref writer, value, 0);
                int length = checked((int)writer.BytesWritten);
                writer.WriteTo(output.GetSpan(length));
                output.Advance(length);
            }
            finally
            {
                writer.Dispose();
            }
        }
    }

    /// <summary>Deserializes exactly one value from a contiguous MessagePack payload.</summary>
    public T Deserialize(ReadOnlySpan<byte> payload)
    {
        var reader = new ReadOnlySpanReadBuffer(payload);
        T value = Read(ref reader, 0);
        MessagePackTokens.CheckEnd(ref reader);
        return value;
    }
}

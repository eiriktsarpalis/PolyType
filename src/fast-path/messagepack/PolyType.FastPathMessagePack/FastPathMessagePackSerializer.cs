using PolyType.MessagePackHelpers;
using SerializerFoundation;
using System.Buffers;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PolyType.FastPathMessagePack;

/// <summary>Registers a closed root type on a top-level partial class.</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class GenerateMessagePackForAttribute(Type type) : Attribute
{
    /// <summary>Gets the type for which code is generated.</summary>
    public Type Type { get; } = type;
}

/// <summary>Statically dispatched MessagePack serialization contract.</summary>
public interface IMessagePackSerializable<T>
{
    /// <summary>Writes one value to the tokenizer.</summary>
    static abstract void Write<TWriter>(ref TWriter writer, T value)
        where TWriter : struct, IWriteBuffer, allows ref struct;

    /// <summary>Reads one value from the tokenizer.</summary>
    static abstract T Read(ref ReadOnlySpanReadBuffer reader);
}

/// <summary>Serializes values with a statically dispatched generated converter.</summary>
public static class FastPathMessagePackSerializer
{
    private const int SerializeScratchSize = 1024;

    /// <summary>Serializes a value to a new byte array.</summary>
    [SkipLocalsInit]
    public static byte[] Serialize<T, TWitness>(T value) where TWitness : IMessagePackSerializable<T>
    {
        unsafe
        {
            // The writer only exposes bytes it has written, so the scratch buffer need not be zeroed.
            Span<byte> scratch = stackalloc byte[SerializeScratchSize];
            var writer = new ArrayPoolListWriteBuffer(scratch);
            try
            {
                TWitness.Write(ref writer, value);
                return writer.ToArray();
            }
            finally
            {
                writer.Dispose();
            }
        }
    }

    /// <summary>Serializes a value directly into the supplied buffer.</summary>
    public static void Serialize<T, TWitness>(IBufferWriter<byte> output, T value) where TWitness : IMessagePackSerializable<T>
    {
        var writer = new BufferWriterWriteBuffer(output);
        TWitness.Write(ref writer, value);
        writer.Flush();
    }

    /// <summary>Deserializes exactly one value from a contiguous MessagePack payload.</summary>
    public static T Deserialize<T, TWitness>(ReadOnlySpan<byte> payload) where TWitness : IMessagePackSerializable<T>
    {
        var reader = new ReadOnlySpanReadBuffer(payload);
        T value = TWitness.Read(ref reader);
        MessagePackTokens.CheckEnd(ref reader);
        return value;
    }
}

/// <summary>Shared wire-level operations for generated MessagePack code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class GeneratedMessagePackHelpers
{
    /// <summary>Checks and increments the nesting depth.</summary>
    public static int Descend(int depth) => MessagePackTokens.Descend(depth);

    /// <summary>Reads a UTF-8 map key without allocating a string.</summary>
    public static ReadOnlySpan<byte> ReadKey(ref ReadOnlySpanReadBuffer reader) => MessagePackTokens.ReadKey(ref reader);

    /// <summary>Reads and validates an array count before allocation.</summary>
    public static int ReadArrayCount(ref ReadOnlySpanReadBuffer reader) => MessagePackTokens.ReadArrayCount(ref reader);

    /// <summary>Reads and validates a map count before allocation.</summary>
    public static int ReadMapCount(ref ReadOnlySpanReadBuffer reader) => MessagePackTokens.ReadMapCount(ref reader);

    /// <summary>Allocates a vector for the specified element type.</summary>
    public static T[] AllocateArray<T>(int count) => count == 0 ? Array.Empty<T>() : new T[count];
}

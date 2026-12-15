using MessagePack;
using PolyType.Abstractions;
using PolyType.Examples.MessagePackSerializer.Converters;
using SerializerFoundation;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace PolyType.Examples.MessagePackSerializer;

public static partial class MessagePackSerializer
{
    private sealed class Builder(ITypeShapeFunc context) : TypeShapeVisitor, ITypeShapeFunc
    {
        private MessagePackConverter<T> GetConverter<T>(ITypeShape<T> shape) =>
            (MessagePackConverter<T>)context.Invoke(shape, this)!;

        object ITypeShapeFunc.Invoke<T>(ITypeShape<T> shape, object? state) =>
            MessagePackScalarConverters.GetConverter(typeof(T)) ?? shape.Accept(this) ?? ThrowUnsupported<T>();

        public override object VisitObject<T>(IObjectTypeShape<T> shape, object? state)
        {
            if (shape.Constructor is not { } constructor || typeof(T) == typeof(object))
            {
                return ThrowUnsupported<T>();
            }

            MessagePackMember<T>[] members = shape.Properties.Select(property => (MessagePackMember<T>)property.Accept(this)!).ToArray();
            return constructor.Accept(this, members)!;
        }

        public override object VisitProperty<T, TProperty>(IPropertyShape<T, TProperty> shape, object? state)
        {
            MessagePackConverter<TProperty> converter = GetConverter(shape.PropertyType);
            Getter<T, TProperty>? getter = shape.HasGetter ? shape.GetGetter() : null;
            Setter<T, TProperty>? setter = shape.HasSetter ? shape.GetSetter() : null;
            byte[] key = Encoding.UTF8.GetBytes(shape.Name);
            byte[] encodedKey = EncodeKey(key);
            return new MessagePackMember<T>(key,
                getter is null ? null : (ref ArrayPoolListWriteBuffer writer, ref T value, int depth) =>
                {
                    writer.WriteRaw(encodedKey);
                    converter.Write(ref writer, getter(ref value), depth);
                },
                setter is null ? null : (ref ReadOnlySpanReadBuffer reader, ref T value, int depth) =>
                    setter(ref value, converter.Read(ref reader, depth)));
        }

        public override object VisitParameter<TState, TParameter>(IParameterShape<TState, TParameter> shape, object? state)
        {
            MessagePackConverter<TParameter> converter = GetConverter(shape.ParameterType);
            Setter<TState, TParameter> setter = shape.GetSetter();
            return new MessagePackMember<TState>(Encoding.UTF8.GetBytes(shape.Name), null,
                (ref ReadOnlySpanReadBuffer reader, ref TState value, int depth) =>
                    setter(ref value, converter.Read(ref reader, depth)));
        }

        public override object VisitConstructor<T, TState>(IConstructorShape<T, TState> shape, object? state)
        {
            MessagePackMember<T>[] members = (MessagePackMember<T>[])state!;
            MessagePackWriteMember<T>[] writers = members.Where(member => member.Write is not null).Select(member => member.Write!).ToArray();
            if (shape.Parameters is [])
            {
                MessagePackMember<T>[] readers = members.Where(member => member.Read is not null).ToArray();
                return new MessagePackDefaultObjectConverter<T>(writers, readers, shape.GetDefaultConstructor());
            }

            MessagePackMember<TState>[] parameters = shape.Parameters.Select(parameter => (MessagePackMember<TState>)parameter.Accept(this)!).ToArray();
            IParameterShape[] requiredParameters = shape.Parameters.Where(parameter => parameter.IsRequired).ToArray();
            return new MessagePackParameterizedObjectConverter<T, TState>(writers, parameters, requiredParameters,
                shape.GetArgumentStateConstructor(), shape.GetParameterizedConstructor());
        }

        public override object VisitEnumerable<T, TElement>(IEnumerableTypeShape<T, TElement> shape, object? state)
        {
            if (shape.Rank != 1 || shape.IsAsyncEnumerable)
            {
                return ThrowUnsupported<T>();
            }

            MessagePackConverter<TElement> element = GetConverter(shape.ElementType);
            if (typeof(T) == typeof(TElement[]))
            {
                return new MessagePackArrayConverter<TElement>(element);
            }

            if (typeof(T) == typeof(List<TElement>) && shape.ConstructionStrategy == CollectionConstructionStrategy.Mutable)
            {
                return new MessagePackListConverter<TElement>(element);
            }

            return shape.ConstructionStrategy switch
            {
                CollectionConstructionStrategy.Mutable => new MessagePackMutableEnumerableConverter<T, TElement>(
                    element, shape.GetGetEnumerable(), shape.GetDefaultConstructor(), shape.GetAppender()),
                CollectionConstructionStrategy.Parameterized => new MessagePackParameterizedEnumerableConverter<T, TElement>(
                    element, shape.GetGetEnumerable(), shape.GetParameterizedConstructor()),
                _ => ThrowUnsupported<T>(),
            };
        }

        public override object VisitDictionary<T, TKey, TValue>(IDictionaryTypeShape<T, TKey, TValue> shape, object? state)
        {
            MessagePackConverter<TKey> key = GetConverter(shape.KeyType);
            MessagePackConverter<TValue> value = GetConverter(shape.ValueType);

            return shape.ConstructionStrategy switch
            {
                CollectionConstructionStrategy.Mutable => new MessagePackMutableDictionaryConverter<T, TKey, TValue>(
                    key, value, shape.GetGetDictionary(), shape.GetDefaultConstructor(), shape.GetInserter(DictionaryInsertionMode.Overwrite)),
                CollectionConstructionStrategy.Parameterized => new MessagePackParameterizedDictionaryConverter<T, TKey, TValue>(
                    key, value, shape.GetGetDictionary(), shape.GetParameterizedConstructor()),
                _ => ThrowUnsupported<T>(),
            };
        }

        public override object VisitEnum<T, TUnderlying>(IEnumTypeShape<T, TUnderlying> shape, object? state) =>
            new MessagePackEnumConverter<T, TUnderlying>(GetConverter(shape.UnderlyingType));

        public override object VisitOptional<T, TElement>(IOptionalTypeShape<T, TElement> shape, object? state) =>
            new MessagePackOptionalConverter<T, TElement>(GetConverter(shape.ElementType), shape.GetDeconstructor(),
                shape.GetNoneConstructor(), shape.GetSomeConstructor());

        public override object VisitSurrogate<T, TSurrogate>(ISurrogateTypeShape<T, TSurrogate> shape, object? state) =>
            new MessagePackSurrogateConverter<T, TSurrogate>(GetConverter(shape.SurrogateType), shape.Marshaler);

        public override object VisitUnion<T>(IUnionTypeShape<T> shape, object? state) => ThrowUnsupported<T>();

        public override object VisitFunction<T, TState, TResult>(IFunctionTypeShape<T, TState, TResult> shape, object? state) => ThrowUnsupported<T>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object ThrowUnsupported<T>() => throw new NotSupportedException($"MessagePack serialization for '{typeof(T)}' is not supported.");

        private static byte[] EncodeKey(byte[] key)
        {
            ArrayBufferWriter<byte> output = new();
            BufferWriterWriteBuffer writer = new(output);
            writer.WriteString(key);
            writer.Flush();
            return output.WrittenSpan.ToArray();
        }
    }
}

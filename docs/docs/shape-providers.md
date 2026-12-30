# Shape providers

This document provides a walkthrough of the built-in type shape providers. These are typically consumed by end users looking to use their types with libraries built on top of the PolyType core abstractions.

## Source Generator

We can use the built-in source generator to auto-generate shape metadata for a user-defined type like so:

```csharp
using PolyType;

[GenerateShape]
partial record Person(string name, int age, List<Person> children);
```

This augments `Person` with an explicit implementation of `IShapeable<Person>`, which can be used as an entry point by libraries targeting PolyType:

```csharp
MyRandomGenerator.Generate<Person>(); // Compiles

public static class MyRandomGenerator
{
    public static T Generate<T>(int seed = 0) where T : IShapeable<T>;
}
```

The source generator also supports shape generation for third-party types using witness types:

```csharp
[GenerateShapeFor<Person[]>]
[GenerateShapeFor<List<int>>]
public partial class Witness; // : IShapeable<Person[]>, IShapeable<List<int>>
```

Alternatively, you can use glob patterns to generate shapes for multiple types at once:

```csharp
// Generate shapes for all types in a namespace
[GenerateShapeFor("MyApp.Dtos.*")]
public partial class Witness;

// Generate shapes matching multiple patterns using multiple attributes
[GenerateShapeFor("MyApp.Dtos.*")]
[GenerateShapeFor("MyApp.Models.*")]
public partial class Witness;

// Mix pattern-based and explicit type generation
[GenerateShapeFor("MyApp.Dtos.*")]
[GenerateShapeFor(typeof(ThirdParty.SpecialType))]
public partial class Witness;
```

Glob patterns support wildcards:
- `*` matches any sequence of characters
- `?` matches a single character

Examples:
- `MyNamespace.*` - all types directly in `MyNamespace`
- `MyNamespace.Dto*` - types in `MyNamespace` starting with "Dto"
- `*.Models.*` - all types in any namespace ending with "Models"

which can be applied against supported libraries like so:

```csharp
MyRandomGenerator.Generate<Person[], Witness>() // Compiles
MyRandomGenerator.Generate<List<int>, Witness>() // Compiles

public static class MyRandomGenerator
{
    public static T Generate<T, TWitness>(int seed = 0) where TWitness : IShapeable<T>;
}
```

The runtime recovers omitted `IsContextual` metadata from older generated providers without requiring those assemblies to be rebuilt. Omitted `UnionKind` values default to `UnionTypeShapeKind.Unknown`. See [contextual representations](specification.md#contextual-representations).

### Custom generation attributes

Library authors can register their attribute classes with an assembly-level <xref:PolyType.Abstractions.GenerateShapeAttributeAttribute> to trigger shape generation for types carrying those attributes.
Its <xref:PolyType.Abstractions.GenerateShapeAttributeAttribute.IncludeMethods>, <xref:PolyType.Abstractions.GenerateShapeAttributeAttribute.Kind>, <xref:PolyType.Abstractions.GenerateShapeAttributeAttribute.Marshaler>, and <xref:PolyType.Abstractions.GenerateShapeAttributeAttribute.InferClosedTypePolymorphism> properties configure the generated shapes in the same way as <xref:PolyType.GenerateShapeAttribute>.
For example, an RPC contract attribute can request public instance methods by default, without requiring its users to add a second annotation.

[!code-csharp[](../CSharpSamples/CustomGenerationAttributes.cs#CustomGenerationAttributes)]

The generator reads registrations from the current assembly and its referenced assemblies before looking for matching annotations.
It does not inspect the declarations of unrelated attribute classes.
For generic attribute classes, register the open type, such as `typeof(ContractAttribute<>)`.

The target type and its containing types must still be partial, and the usual restrictions on static and open generic types apply.
An explicit <xref:PolyType.GenerateShapeAttribute> on the target replaces the custom attribute's defaults.
When multiple registered attributes annotate a type, the first annotation supplies its defaults.
If an attribute type is registered more than once, the first registration in the current assembly takes precedence over references; otherwise the first referenced registration is used.
Attribute inheritance does not trigger generation.

Unlike <xref:PolyType.GenerateShapeAttribute>, the registration is retained in compiled metadata, so a library-defined attribute works in consuming projects.
It triggers only source generation and does not change the reflection provider's configuration.

## Reflection Provider

PolyType includes a reflection-based provider that resolves shape metadata at run time:

```csharp
using PolyType.ReflectionProvider;

ITypeShapeProvider provider = ReflectionTypeShapeProvider.Default;
var shape = (ITypeShape<Person>)provider.GetTypeShape(typeof(Person));
```

Which can be consumed by supported libraries as follows:

```csharp
MyRandomGenerator.Generate<Person>(ReflectionTypeShapeProvider.Default);
MyRandomGenerator.Generate<Person[][]>(ReflectionTypeShapeProvider.Default);
MyRandomGenerator.Generate<List<int>>(ReflectionTypeShapeProvider.Default);

public static class MyRandomGenerator
{
    public static T Generate<T>(ITypeShapeProvider provider);
}
```

By default, the reflection provider uses dynamic methods (Reflection.Emit) to speed up reflection, however, this might not be desirable when running on certain platforms (e.g., Blazor WebAssembly). It can be turned off using the relevant constructor parameter:

```csharp
ITypeShapeProvider provider = new ReflectionTypeShapeProvider(useReflectionEmit: false);
```

## C# union types

Both providers follow the C# compiler's rules for identifying [union types](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/union).

```csharp
[GenerateShape]
public partial union Response(string?, ApiError);

public record ApiError(int Code, string Message);
```

The generated shape has `UnionKind = UnionTypeShapeKind.CSharpUnion`, with separate string and `ApiError` case shapes.

C# union shapes work on all supported target frameworks when the type is compiled with a union-capable compiler and the necessary runtime contracts are available.

Explicit type-shape kind/surrogate overrides retain their precedence. If a marked class also registers derived wrapper types using `DerivedTypeShapeAttribute` or `KnownTypeAttribute`, that explicit hierarchy configuration takes precedence over automatic C# union inference.

See the [union mapping specification](specification.md#union-types) for case metadata and validation rules.

## Shape attributes

PolyType exposes a number of attributes that tweak aspects of the generated shape. These attributes are recognized both by the source generator and the reflection provider.

### TypeShapeAttribute

The <xref:PolyType.TypeShapeAttribute> attribute can be applied on type declarations to customize their generated shapes. It is independent of the <xref:PolyType.GenerateShapeAttribute> attribute since it doesn't trigger the source generator and is recognized by the reflection-based provider.

The `Kind` property can be used to override the default shape kind for a particular type:

```csharp
[TypeShape(Kind = TypeShapeKind.Object)]
class MyList : List<int>
{
    public int Value { get; set; }
}
```

The above will instruct the providers to generate an object shape as opposed to an enumerable shape that is the default. It can also be used to completely disable any nested member resolution for a given type:

```csharp
[TypeShape(Kind = TypeShapeKind.None)]
record MyPoco(int Value);
```

#### Surrogate types

The `TypeShape` attribute can also be used to specify marshalers to surrogate types:

```csharp
[TypeShape(Marshaler = typeof(EnvelopeMarshaler))]
record Envelope(string Value);

class EnvelopeMarshaler : IMarshaler<Envelope, string>
{
    public string? Marshal(Envelope? envelope) => envelope?.Value;
    public Envelope? Unmarshal(string? surrogateString) => surrogateString is null ? null : new(surrogateString);
}
```

The above configures `Envelope` to admit a string-based shape using the specified surrogate representation. In other words, it assumes a string schema instead of that of an object. Surrogates are used as a more versatile alternative compared to format-specific converters.

In the following example, we marshal the internal state of an object to a surrogate struct:

```csharp
[TypeShape(Marshaler = typeof(Marshaler))]
public class PocoWithInternalState(int value1, string value2)
{
    private readonly int _value1 = value1;
    private readonly string _value2 = value2;

    public record struct Surrogate(int Value1, string Value2);

    public sealed class Marshaler : IMarshaler<PocoWithInternalState, Surrogate>
    {
        public Surrogate Marshal(PocoWithInternalState? poco) => poco is null ? default : new(poco._value1, poco._value2);
        public PocoWithInternalState Unmarshal(Surrogate surrogate) => new(surrogate._value1, surrogate._value2 ?? "");
    }
}
```

It's possible to define marshalers for generic types, provided that the type parameters of the Marshaler match the type parameters of declaring type:

```csharp
[TypeShape(Marshaler = typeof(Marshaler<>))]
public record MyPoco<T>(T Value);

public class Marshaler<T> : IMarshaler<MyPoco<T>, T>
{
    public T? Marshal(MyPoco<T>? value) => value is null ? default : value.Value;
    public MyPoco<T>? Unmarshal(T? value) => value is null ? null : new(value);
}

[GenerateShapeFor<MyPoco<string>>]
public partial class Witness;
```

The above will configure `MyPoco<string>` with a Marshaler of type `Marshaler<string>`. Nested generic Marshalers are also supported:

```csharp
[TypeShape(Marshaler = typeof(MyPoco<>.Marshaler))]
public record MyPoco<T>(T Value)
{
    public class Marshaler : IMarshaler<MyPoco<T>, T>
    {
        /* Implementation goes here */
    }
}
```

#### Associated types

The `TypeShape` attribute can also be used to specify associated types for the target type.
In the context of source generated/AOT applications, this provides a Reflection-free way to leap from one @PolyType.ITypeShape to an associated shape, and get all the functionality of the associated shape.
For example, serializers may need to jump from a type shape to its converter.

[!code-csharp[](../CSharpSamples/AssociatedTypes.cs#TypeShapeOneType)]

Use the <xref:PolyType.ITypeShape.GetAssociatedTypeShape*> method to obtain the shape of an associated type.
The <xref:PolyType.SourceGenModel.SourceGenTypeShapeProvider> implementation of this method requires that the associated types be pre-determined at compile time via attributes.
The <xref:PolyType.ReflectionProvider.ReflectionTypeShapeProvider> is guaranteed to work with all types and therefore does _not_ require these attributes.
Thus, it can be valuable to test your associated types code with the source generation provider to ensure your code is AOT-compatible.

An associated type must have at least `internal` visibility for its shape to be generated for use within its same assembly.
Making the type `public` is highly recommended so that when the data type is used in other assemblies, the associated type's shape is available from their context as well.

Registering associated types is particularly important when the associated type is generic, and the generic type arguments come from the target type.

[!code-csharp[](../CSharpSamples/AssociatedTypes.cs#GenericAssociatedType)]

Associated shapes can be only partially defined.
If for example you only need to be able to activate an instance of an associated type but don't need its properties (and their respective types) defined, you can indicate this and shrink the output of source generation.
This can be appropriate for a serializer that needs to jump from a generic data type to a generic converter, for example.

[!code-csharp[](../CSharpSamples/AssociatedTypes.cs#SerializerConverter)]

Only <xref:PolyType.SourceGenModel.SourceGenTypeShapeProvider> produces partial shapes.
The <xref:PolyType.ReflectionProvider.ReflectionTypeShapeProvider> always produces complete shapes.

At present, only <xref:PolyType.Abstractions.IObjectTypeShape> shapes are generated partially.
Shapes for collections, enums, unions, etc. are generated as full shapes.

Type associations can be defined directly on the originating type via <xref:PolyType.AssociatedTypeShapeAttribute.AssociatedTypes> when that type and its associated type are in the same assembly.
When the associated type is in another assembly, use <xref:PolyType.TypeShapeExtensionAttribute.AssociatedTypes> in the assembly that declares the associated type.
You can also define a custom attribute that can define associated types by attributing your own custom attribute with @PolyType.Abstractions.AssociatedTypeAttributeAttribute.

### TypeShapeExtensionAttribute

The <xref:PolyType.TypeShapeExtensionAttribute> is an assembly-level attribute.
It is very similar to <xref:PolyType.TypeShapeAttribute>, but it is used to customize the generated shape for a type that your assembly does not declare.

### Polymorphic types

The `DerivedTypeShape` attribute can be used to declare polymorphic type hierarchies for classes and interfaces:

```csharp
[DerivedTypeShape(typeof(Horse))]
[DerivedTypeShape(typeof(Dog))]
[DerivedTypeShape(typeof(Cat))]
interface IAnimal;

class Dog : IAnimal;
class Cat : IAnimal;
class Horse : IAnimal;
```

The above incorporates the shapes for `Cat`, `Dog` and `Horse` as polymorphic cases in the shape of `IAnimal`.
Serializing an instance of type `Dog` as `IAnimal` using the example JSON serializer will produce the following payload:

```JSON
{ "$type": "Dog" }
```

Each derived type declaration is given a unique string identifier (the name) and a unique integer identifier (the tag).
The former is used as a type discriminator in the case of text-based formats like XML or JSON and the latter is used
as a discriminator in compact binary formats like CBOR or MessagePack. Either name or tag can be specified explicitly
for each derived type declaration:

```csharp
[DerivedTypeShape(typeof(Leaf), Name = "leaf", Tag = 5)]
[DerivedTypeShape(typeof(Node), Name = "node", Tag = 6)]
abstract record BinTree;
abstract record Leaf : BinTree;
abstract record Node(int label, int left, int right) : BinTree;
```

If left unset, the name of a derived type defaults to its type name (i.e. `nameof(TDerived)`) and the tag corresponds to the attribute declaration order.
It should be noted that mono reflection does not preserve attribute declaration ordering, so it is recommended that applications targeting mono should either use the source generator or explicitly set the tags for all model types.

For the case of unregistered derived types, PolyType applies a "nearest known ancestor" resolution algorithm. Given the type hierarchy

```csharp
[DerivedTypeShape(typeof(Horse))]
[DerivedTypeShape(typeof(Cow))]
class Animal;
class Horse : Animal;
class Cow : Animal;

class Pony : Horse;
class Chicken : Animal;
```

instances of type `Pony` will resolve as `Horse` and instances of type `Chicken` will resolve as the `Animal` base. Note that this can result in undefined behavior in the case of diamonds in interface hierarchies:

```csharp
[DerivedTypeShape(typeof(IDerived1))]
[DerivedTypeShape(typeof(IDerived2))]
interface IBase;
interface IDerived1 : IBase;
interface IDerived2 : IBase;

class Impl : IDerived1, IDerived2;
```

Instances of type `Impl` could resolve as either `IDerived1` or `IDerived2`, depending on the particular runtime and shape provider implementation. This ambiguity can be resolved by explicitly adding a `DerivedTypeShape` declaration for `Impl` or any intermediate interface type implementing both `IDerived1` and `IDerived2`.

#### Closed class hierarchies

`InferClosedTypePolymorphism` infers polymorphic cases for a closed class:

```csharp
[GenerateShape, TypeShape(InferClosedTypePolymorphism = true)]
public closed partial class Animal;

public sealed class Zebra : Animal;
public closed class Dog : Animal;
public sealed class Labrador : Dog;
public sealed class Collie : Dog;
```

The shape for `Animal` has `UnionKind = UnionTypeShapeKind.TypeHierarchy` and registers `Zebra`, `Labrador`,
and `Collie`. The closed `Dog` branch is expanded rather than registered as a case.
Enabled closed-class inference takes precedence over automatic C# union member-pattern recognition.

Inference follows closed branches recursively and stops at non-closed classes, including abstract classes.
Configuration on an intermediate closed class applies to its own shape, not to inference for an ancestor.
The setting does not propagate to subclasses. A closed class with no terminal subclasses still produces
a union shape with no cases.

For generator-only configuration, the property is also available on `GenerateShapeAttribute` and both
`GenerateShapeForAttribute` forms. For example, `[GenerateShape(InferClosedTypePolymorphism = true)]`
combines generation and inference in one annotation. On `GenerateShapeForAttribute`, the setting applies
to the requested type or types matched by its pattern, not to the witness type. Use `TypeShapeAttribute`
or `TypeShapeExtensionAttribute` when the setting should also apply to reflection.
Omitting `IncludeMethods` on a pattern declaration preserves existing method inclusion configuration.

Both providers preserve the compiler's recorded order. Inferred names use PolyType's existing type-name
formatter, and numeric tags follow registration order with `IsTagSpecified = false`. Note that changing
the hierarchy can change implicit tags. Use explicit registrations when a serialized contract needs
stable identifiers.

Explicit `DerivedTypeShape` registrations take precedence over `KnownType` registrations, which take
precedence over inference. The generator reports `PT0030` when explicit registrations suppress an
enabled inference setting. The annotated type must still be closed in that case.

An inferred case must be at least as accessible as the original requesting base, including its containing
types. A case that the generator cannot reference, or a generic case that cannot be resolved against
the requested base, is an error rather than an omitted registration.

The property defaults to `false` and is also available on `TypeShapeExtensionAttribute` for external types.
Omitting the property is distinct from explicitly setting it to `false`; conflicting explicit settings
are rejected. Enabling inference on a non-closed type, or combining it with a marshaler or an explicit
kind other than `TypeShapeKind.Union`, is also rejected.

#### Generic polymorphism

`DerivedTypeShape` accepts both closed and open generic types. When the derived type is a constructed generic, it is registered as-is:

```csharp
[DerivedTypeShape(typeof(Derived<int>), Name = "DerivedInt")]
[DerivedTypeShape(typeof(Derived<string>), Name = "DerivedString")]
partial record Base
{
    public record Derived<T>(T Value) : Base;
}
```

When the derived type is an open generic, PolyType attempts to unify its base specification with the requested closed base type at shape resolution time. A single attribute can therefore cover multiple closed instantiations when each specialization satisfies the derived type's base specification and generic constraints. The following patterns are supported:

```csharp
// 1. Identity binding — derived's parameters flow through directly.
[DerivedTypeShape(typeof(Derived<>), Name = "Derived")]
partial record Base<T>;
record Derived<T>(T Value) : Base<T>;

// 2. Reordered or remapped parameters.
[DerivedTypeShape(typeof(Reordered<,>))]
partial record Base<T1, T2>;
record Reordered<U, V>(U Left, V Right) : Base<V, U>;

// 3. Partial concretization — derived pins down some base parameters.
[DerivedTypeShape(typeof(Partial<>))]
partial record Base<T1, T2>;
record Partial<T>(T Value) : Base<T, int>;

// 4. Wrapped or nested type arguments.
[DerivedTypeShape(typeof(Wrapped<>))]
partial record Base<T>;
record Wrapped<T>(List<T> Data) : Base<List<T>>;

// 5. Interface bases — at most one matching instantiation per closed base.
[DerivedTypeShape(typeof(Impl<>))]
partial interface IBase<T>
{
    T? Value { get; }
}
record Impl<T>(T? Value) : IBase<T>;

// 6. Multi-level hierarchies — substitution flows through intermediate generic ancestors.
[DerivedTypeShape(typeof(Leaf<>))]
partial record Base<T>;
record Mid<T> : Base<List<T>>;
record Leaf<T>(List<T> Items) : Mid<T>;
```

Open generic derived types are rejected at compile time (for the source generator) or shape-construction time (for the reflection provider) when the registration cannot be resolved for the requested base type:

* The derived type does not derive from or implement *any* instantiation of the base type.
* The derived type targets a different construction of the generic base — e.g. `Derived<T> : Base<T, int>` registered for `Base<string, string>`.
* The derived type has type parameters that cannot be inferred from any base specification — e.g. `Derived<T, U> : Base<T>` leaves `U` unbound.
* The inferred type arguments do not satisfy a generic constraint declared by the derived type.
* The derived type matches more than one ancestor instantiation of the base — only relevant for interface bases.

The source generator emits diagnostic `PT0013` for these failures with a short message describing the reason; the reflection provider throws `InvalidOperationException` with an equivalent message. Invalid subtype registrations and duplicate metadata produce `PT0011` and `PT0012`, respectively. These diagnostics are non-configurable errors: suppressing one would otherwise let source generation silently omit an invalid registration and produce a hierarchy that differs from reflection.

Every declared registration participates in the union configuration. PolyType does not filter registrations that only apply to another closed construction of the base. For example, registering both `Cat : Animal<int>` and `Dog : Animal<string>` on `Animal<T>` makes the configuration invalid for either closed base because one registration is not assignable. Define separate closed base declarations when different constructions require different derived-type sets.

### PropertyShapeAttribute

Configures aspects of a generated property shape, for example:

```csharp
class UserData
{
    [PropertyShape(Name = "id", Order = 0)]
    public required string Id { get; init; }

    [PropertyShape(Name = "name", Order = 1)]
    public string? Name { get; init; }

    [PropertyShape(Ignore = true)]
    public string? UserSecret { get; init; }
}
```

Compare with `System.Runtime.Serialization.DataMemberAttribute` and `Newtonsoft.Json.JsonPropertyAttribute`.

#### Property skip policies

<xref:PolyType.PropertySkipCondition> configures when a consuming library should omit a property value:

```csharp
class InventoryItem
{
    [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)]
    public int Stock { get; set; }

    [PropertyShape(SkipPolicy = typeof(SkipEmptyTextPolicy))]
    public string? Note { get; set; }

    [PropertyShape(SkipPolicy = typeof(SkipEmptyArrayPolicy<>))]
    public string[]? Tags { get; set; }
}

public sealed class SkipEmptyTextPolicy : IPropertySkipPolicy<string>
{
    public bool ShouldSkipOnWrite(in string? value) => string.IsNullOrEmpty(value);
    public bool ShouldSkipOnRead(in string? value) => string.IsNullOrEmpty(value);
}

public sealed class SkipEmptyArrayPolicy<T> : IPropertySkipPolicy<T[]>
{
    public bool ShouldSkipOnWrite(in T[]? value) => value is null or { Length: 0 };
    public bool ShouldSkipOnRead(in T[]? value) => value is null or { Length: 0 };
}
```

For `Tags`, both providers infer `T = string` and instantiate `SkipEmptyArrayPolicy<string>`. Type arguments are inferred by matching the policy's `IPropertySkipPolicy<TProperty>` implementation against the property's exact type, rather than by copying the declaring type's arguments. This also supports inherited implementations, nested policy types, and reordered type parameters. Every type parameter must be inferred unambiguously, and the inferred arguments must satisfy the policy's generic constraints.

The built-in conditions have the following behavior:

| Condition | Skip when writing | Skip when reading |
|-----------|-------------------|-------------------|
| `Never` | Never | Never |
| `Always` | Always | Always |
| `WhenWritingDefault` | Value equals `default(TProperty)` | Never |
| `WhenWritingNull` | Value is `null` | Never |
| `WhenWriting` | Always | Never |
| `WhenReading` | Never | Always |

`WhenWritingDefault` uses `EqualityComparer<TProperty>.Default`. Property initializers and `DefaultValueAttribute` do not affect that comparison. `WhenWritingNull` never skips non-nullable value types.

Custom policies implement <xref:PolyType.IPropertySkipPolicy`1> for the property's exact type. An annotation can specify a closed type or an open generic type that resolves to a unique closed implementation. The resolved type must be concrete, with a public parameterless constructor; structs can use their implicit default constructor. Policy instances are cached by shapes and must support concurrent calls. Specifying both `SkipCondition` and `SkipPolicy`, even with `SkipCondition = PropertySkipCondition.Never`, is invalid.

Both providers expose the resolved policy through `IPropertyShape<TDeclaringType, TPropertyType>.SkipPolicy`. Unconfigured properties and `Never` return `null`, so the default execution path needs only a null check. Consuming libraries decide whether to honor these policies; they do not change the getter or setter delegates. Unlike `Ignore = true`, a skip policy does not remove a property from the model. The JSON serializer example honors both checks.

A read policy inspects the decoded incoming value before nullability validation or assignment. Skipping preserves the existing property value, or leaves a constructor argument or member initializer unset. Optional arguments retain their defaults; required arguments still fail required-value validation. Constructor parameter and member-initializer shapes inherit the associated property's policy. Unrelated method and function parameters have no policy.

Note that all checks operate on values: writing still invokes the getter, and reading still decodes the input. Even `Always` and `WhenReading` can therefore fail while decoding incompatible input, unlike System.Text.Json's early-ignore behavior.

### ConstructorShapeAttribute

Can be used to pick a specific constructor for a given type, if there is ambiguity:

```csharp
class PocoWithConstructors
{
    public PocoWithConstructors();
    [ConstructorShape] // <--- Only use this constructor in PolyType apps
    public PocoWithConstructors(int x1, int x2);
}
```

Compare with `System.Text.Json.Serialization.JsonConstructorAttribute`.

### ParameterShapeAttribute

Configures aspects of a constructor parameter shape:

```csharp
class PocoWithConstructors
{
    public PocoWithConstructors([ParameterShape(Name = "name")] string x1, [ParameterShape(Name = "age")] int x2);
}
```

### Including method shapes for RPC

PolyType supports the creation of RPC libraries capable of invoking methods of user-defined types. Users can opt in by configuring the <xref:PolyType.TypeShapeAttribute.IncludeMethods> which generates shapes for a type's methods and their parameters:

```csharp
[TypeShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public class UserService
{
    public async ValueTask<User> GetUserAsync(int userId)
    {
        // Implementation
    }
    
    public async ValueTask<bool> UpdateUserAsync(User user)
    {
        // Implementation
    }
}
```

Method shapes enable libraries to automatically generate RPC handlers, HTTP endpoints, or dynamic invocation logic. For example, the `JsonFunc` abstraction in `PolyType.Examples` wraps methods with JSON-based parameter marshaling:

```csharp
ITypeShape<UserService> serviceShape = ...;
IMethodShape getUserMethod = serviceShape.Methods.First(m => m.Name == "GetUserAsync");

JsonFunc jsonFunc = JsonSerializerTS.CreateJsonFunc(getUserMethod, new UserService());
JsonElement result = await jsonFunc.Invoke("""{"userId": 123}""");
```

### DataContract support

PolyType includes limited support for types using [data contract annotations](https://learn.microsoft.com/dotnet/framework/wcf/feature-details/using-data-contracts).

Types annotated with [`DataContractAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datacontractattribute) will only include member shapes annotated with [`DataMemberAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datamemberattribute), resolving shape information from the attribute where applicable.
Members annotated with <xref:PolyType.PropertyShapeAttribute> will also be included, with <xref:PolyType.PropertyShapeAttribute> taking precedence over [`DataMemberAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datamemberattribute) in case of conflicts.
`DataMember(EmitDefaultValue = false)` supplies a `WhenWritingDefault` skip policy when the member is resolved using its data-member settings. A `PropertyShapeAttribute` annotation suppresses this mapping, including when it only specifies `Name` or leaves all settings unspecified. `EmitDefaultValue = true` supplies no skip policy.
Data contract types annotated with [`KnownTypeAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.knowntypeattribute) will be mapped to union shapes following the same rules as <xref:PolyType.DerivedTypeShapeAttribute>.
Types annotated with [`KnownTypeAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.knowntypeattribute) are recognized regardless of whether [`DataContractAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datacontractattribute) is present, consistent with how `DataContractSerializer` honors known types on plain types. If the type also declares <xref:PolyType.DerivedTypeShapeAttribute> annotations, those take precedence and any [`KnownTypeAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.knowntypeattribute) annotations are ignored.

Types not annotated with [`DataContractAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datacontractattribute) ignore [`DataMemberAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.datamemberattribute) annotations, but will honor [`IgnoreDataMemberAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.ignoredatamemberattribute) annotations if present.

The [`EnumMemberAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.enummemberattribute) is supported for enum types, with <xref:PolyType.EnumMemberShapeAttribute> annotations taking precedence.

The attributes [`CollectionDataContractAttribute`](https://learn.microsoft.com/dotnet/api/system.runtime.serialization.collectiondatacontractattribute) and [`ServiceContractAttribute`](https://learn.microsoft.com/dotnet/api/system.servicemodel.servicecontractattribute) are currently not supported by PolyType.
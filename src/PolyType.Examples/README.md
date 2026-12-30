# PolyType.Examples

Includes a set of reference library implementations built on top of the PolyType abstractions. These include:

* A serializer built on top of System.Text.Json,
* A serializer built on top of System.Xml,
* A serializer built on top of System.Formats.Cbor,
* A [map-based MessagePack serializer](../fast-path/messagepack/README.md) using MessagePack-CSharp v4 tokenizers (.NET 10+),
* A YAML serializer built on top of YamlDotNet,
* A `ConfigurationBinder` like implementation,
* A dependency injection implementation,
* A simple pretty-printer for .NET values,
* A generic random value generator based on `System.Random`,
* A JSON schema generator for .NET types,
* An object graph cloning function,
* A structural `IEqualityComparer<T>` generator for POCOs and collections,
* An object validator in the style of System.ComponentModel.DataAnnotations.
* A simple .NET object mapper.

The examples are provided for demonstrational purposes and are not intended for production use.
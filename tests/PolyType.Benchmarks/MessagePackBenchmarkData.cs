using MessagePack;
using PolyType;
using PolyType.FastPathMessagePack;

[GenerateShapeFor<MessagePackSmallPoco>]
[GenerateShapeFor<MessagePackImmutablePoco>]
[GenerateShapeFor<MessagePackWidePoco>]
[GenerateShapeFor<MessagePackSmallPoco[]>]
[GenerateShapeFor<MessagePackWidePoco[]>]
[GenerateShapeFor<MessagePackEnvelope>]
[GenerateShapeFor<CitmCatalog[]>]
[GenerateShapeFor<int>]
[GenerateShapeFor<string>]
[GenerateMessagePackFor(typeof(MessagePackSmallPoco))]
[GenerateMessagePackFor(typeof(MessagePackImmutablePoco))]
[GenerateMessagePackFor(typeof(MessagePackWidePoco))]
[GenerateMessagePackFor(typeof(MessagePackSmallPoco[]))]
[GenerateMessagePackFor(typeof(MessagePackWidePoco[]))]
[GenerateMessagePackFor(typeof(MessagePackEnvelope))]
[GenerateMessagePackFor(typeof(CitmCatalog[]))]
[GenerateMessagePackFor(typeof(int))]
[GenerateMessagePackFor(typeof(string))]
[MessagePackSerializable<MessagePackSmallPoco[]>]
[MessagePackSerializable<MessagePackWidePoco[]>]
[MessagePackSerializable<CitmCatalog[]>]
public partial class MessagePackBenchmarkWitness;

[MessagePackObject(keyAsPropertyName: true)]
public sealed partial class MessagePackSmallPoco
{
    public int SomeInt { get; set; }
    public string? SomeString { get; set; }
}

[MessagePackObject(keyAsPropertyName: true)]
public sealed partial record MessagePackImmutablePoco(int Id, string Name);

[MessagePackObject(keyAsPropertyName: true)]
public sealed partial class MessagePackWidePoco
{
    public int Id { get; set; }
    public int Version { get; set; }
    public int Count { get; set; }
    public long Total { get; set; }
    public double Ratio { get; set; }
    public bool Active { get; set; }
    public bool Archived { get; set; }
    public string? Name { get; set; }
    public string? DisplayName { get; set; }
    public string? Description { get; set; }
    public string? Note { get; set; }
    public int? ParentId { get; set; }
    public int? Revision { get; set; }
    public int[]? Samples { get; set; }
    public MessagePackSmallPoco? Child { get; set; }
}

[MessagePackObject(keyAsPropertyName: true)]
public sealed partial class MessagePackEnvelope
{
    public string? Title { get; set; }
    public List<MessagePackSmallPoco>? Items { get; set; }
    public Dictionary<string, MessagePackWidePoco>? Index { get; set; }
}

internal static class MessagePackBenchmarkData
{
    public static T Create<T>()
    {
        object value = typeof(T) switch
        {
            var t when t == typeof(MessagePackSmallPoco) => new MessagePackSmallPoco { SomeInt = 42, SomeString = "Hello, World!" },
            var t when t == typeof(MessagePackImmutablePoco) => new MessagePackImmutablePoco(128, "東京"),
            var t when t == typeof(MessagePackWidePoco) => Wide(512),
            var t when t == typeof(MessagePackSmallPoco[]) => Enumerable.Range(0, 256).Select(Small).ToArray(),
            var t when t == typeof(MessagePackWidePoco[]) => Enumerable.Range(0, 8192).Select(Wide).ToArray(),
            var t when t == typeof(CitmCatalog[]) => CitmCatalog.CreateBatch(),
            var t when t == typeof(MessagePackEnvelope) => new MessagePackEnvelope
            {
                Title = "Mixed nested payload",
                Items = Enumerable.Range(0, 64).Select(Small).ToList(),
                Index = Enumerable.Range(0, 32).ToDictionary(i => $"item-{i}", Wide),
            },
            var t when t == typeof(int) => 42,
            var t when t == typeof(string) => "Hello, PolyType!",
            _ => throw new NotSupportedException($"No MessagePack benchmark data for '{typeof(T)}'."),
        };

        return (T)value;
    }

    private static MessagePackSmallPoco Small(int id) => new() { SomeInt = id, SomeString = id % 4 == 0 ? null : "sample" };

    private static MessagePackWidePoco Wide(int id) => new()
    {
        Id = id,
        Version = 1,
        Total = 1_000_000_000L + id,
        Ratio = 0.125,
        Active = id % 2 == 0,
        Name = $"Entry {id}",
        DisplayName = $"Übersicht {id}",
        Description = "A longer UTF-8 property value with ASCII and non-ASCII text: Καλημέρα 世界.",
        ParentId = id % 3 == 0 ? id / 3 : null,
        Samples = [-64, 0, 127, 128, 65_536],
        Child = Small(id),
    };
}

using BenchmarkDotNet.Running;
using PolyType;
using PolyType.FastPathCbor;
using PolyType.FastPathJson;
using PolyType.FastPathMessagePack;
using System.Reflection;

if (args is ["--validate-json"])
{
    Validate<int, JsonBenchmarkWitness>();
    Validate<string, JsonBenchmarkWitness>();
    Validate<int[], JsonBenchmarkWitness>();
    Validate<List<int>, JsonBenchmarkWitness>();
    Validate<Dictionary<string, int>, JsonBenchmarkWitness>();
    Validate<MyPoco, JsonBenchmarkWitness>();
    Validate<LargePoco, JsonBenchmarkWitness>();
    Validate<CitmCatalog[], JsonBenchmarkWitness>();
    Validate<LargePoco[], JsonBenchmarkWitness>();
    return;
}

if (args is ["--validate-messagepack"])
{
    ValidateMessagePack<MessagePackSmallPoco, MessagePackBenchmarkWitness>();
    ValidateMessagePack<MessagePackImmutablePoco, MessagePackBenchmarkWitness>();
    ValidateMessagePack<MessagePackWidePoco, MessagePackBenchmarkWitness>();
    ValidateMessagePack<MessagePackSmallPoco[], MessagePackBenchmarkWitness>();
    ValidateMessagePack<MessagePackWidePoco[], MessagePackBenchmarkWitness>();
    ValidateMessagePack<MessagePackEnvelope, MessagePackBenchmarkWitness>();
    ValidateMessagePack<CitmCatalog[], MessagePackBenchmarkWitness>();
    ValidateMessagePack<int, MessagePackBenchmarkWitness>();
    ValidateMessagePack<string, MessagePackBenchmarkWitness>();
    return;
}

var assembly = Assembly.GetExecutingAssembly();
var switcher = new BenchmarkSwitcher(assembly);
var summaries = switcher.Run(args);
if (summaries.Any(summary => summary.HasCriticalValidationErrors || summary.Reports.Any(report => !report.Success)))
{
    Environment.ExitCode = 1;
}

static void Validate<T, TConverter>() where TConverter : IJsonSerializable<T>, ICborSerializable<T>
{
    var benchmark = new JsonSerializeBenchmark<T, TConverter>();
    try
    {
        benchmark.Setup();
        Console.WriteLine($"{typeof(T)}: {benchmark.PayloadBytes:N0} JSON bytes, {benchmark.CborPayloadBytes:N0} CBOR bytes; all serializers and round trips agree.");
    }

    finally
    {
        benchmark.Cleanup();
    }
}

static void ValidateMessagePack<T, TWitness>() where TWitness : IShapeable<T>, IMessagePackSerializable<T>
{
    var benchmark = new MessagePackBenchmark<T, TWitness>();
    benchmark.Setup();
    Console.WriteLine($"{typeof(T)}: {benchmark.PayloadBytes:N0} bytes; all writers and readers agree.");
}
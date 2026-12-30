using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PolyType.FastPathCbor.SourceGenerator;
using System.Collections.Immutable;
using System.Formats.Cbor;
using Xunit;

namespace PolyType.FastPathCbor.Tests;

public static class GeneratorTests
{
    private static readonly CSharpParseOptions s_parseOptions = new(LanguageVersion.Preview);

    [Fact]
    public static void ExpandingGenericRecursionProducesDiagnosticAndPreservesIndependentRoots()
    {
        var result = Run("""
            [GenerateCborFor<Node<int>>]
            [GenerateCborFor<int>]
            public partial class Witness;
            public class Node<T> { public Node<System.Collections.Generic.List<T>>? Next { get; set; } }
            """);

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("FC0002", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("maximum traversal depth of 128", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(result.Compilation.GetTypeByMetadataName("Witness")!.AllInterfaces, i =>
            i.OriginalDefinition.MetadataName == "ICborSerializable`1" && i.TypeArguments[0].SpecialType is SpecialType.System_Int32);
        Assert.DoesNotContain(result.Compilation.GetDiagnostics(TestContext.Current.CancellationToken), d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("[GenerateCbor] public class Payload;", "FC0001")]
    [InlineData("[GenerateCbor] public partial class Payload<T>;", "FC0001")]
    [InlineData("[GenerateCborFor<object>] public partial class Witness;", "FC0002")]
    [InlineData("[GenerateCborFor(typeof(System.Collections.Generic.List<>))] public partial class Witness;", "FC0002")]
    [InlineData("[GenerateCborFor<int[,]>] public partial class Witness;", "FC0002")]
    [InlineData("[GenerateCborFor<E>] public partial class Witness; public enum E : byte { A }", "FC0002")]
    [InlineData("[GenerateCbor] public partial class Payload { public System.Action Callback { get; set; } }", "FC0002")]
    [InlineData("[GenerateCbor] public partial class Payload { public int Value { get; init; } = 42; }", "FC0002")]
    [InlineData("[GenerateCbor] public partial class Payload { public System.Collections.Generic.HashSet<int> Items { get; set; } }", "FC0002")]
    public static void UnsupportedContractsProduceDiagnostics(string source, string id)
    {
        var result = Run(source);
        Assert.Contains(result.Diagnostics, d => d.Id == id && d.Severity is DiagnosticSeverity.Error);
        Assert.Empty(result.Driver.GetRunResult().Results.Single().GeneratedSources);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id == "CS8785");
    }

    [Theory]
    [InlineData("[GenerateCbor] public partial record Payload(int Number, string Text);")]
    [InlineData("""
        [GenerateCborFor<System.Collections.Generic.List<Node>>] public partial struct Witness;
        public record Node(int Value, System.Collections.Generic.List<Node> Children);
        """)]
    [InlineData("""
        public partial class Outer
        {
            [GenerateCbor] public readonly partial record struct Payload(int Value);
        }
        """)]
    [InlineData("""
        [GenerateCborFor<int[][]>]
        [GenerateCborFor<System.Collections.Generic.List<System.Collections.Generic.List<string>>>]
        [GenerateCborFor<System.Collections.Generic.Dictionary<int, string>>]
        public partial struct Witness;
        """)]
    public static void GeneratedConsumersCompileWithoutPolyTypeRuntime(string source)
    {
        var result = Run(source);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Empty(result.Compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
        using MemoryStream assembly = new();
        var emit = result.Compilation.Emit(assembly, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
    }

    [Theory]
    [InlineData("// unrelated edit")]
    [InlineData("public class Unrelated { public int Number => 42; }")]
    public static void UnrelatedEditsReuseCachedEmission(string source)
    {
        var first = Run("[GenerateCbor] public partial record Payload(int Number);");
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, s_parseOptions, cancellationToken: TestContext.Current.CancellationToken);
        GeneratorDriver second = first.Driver.RunGeneratorsAndUpdateCompilation(first.Input.AddSyntaxTrees(tree),
            out _, out ImmutableArray<Diagnostic> diagnostics, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);
        var outputs = second.GetRunResult().Results.Single().TrackedSteps["FastPathCborModel"].SelectMany(s => s.Outputs).ToArray();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, output => Assert.True(output.Reason is IncrementalStepRunReason.Unchanged or IncrementalStepRunReason.Cached));
    }

    [Theory]
    [InlineData("object")]
    [InlineData("System.Action")]
    public static void UnsupportedRootsDoNotSuppressOtherRoots(string type)
    {
        var result = Run($"[GenerateCborFor<{type}>] [GenerateCborFor<int>] public partial struct Witness;");
        Assert.Single(result.Diagnostics, d => d.Id == "FC0002");
        Assert.Contains(result.Compilation.GetTypeByMetadataName("Witness")!.AllInterfaces, i =>
            i.OriginalDefinition.MetadataName == "ICborSerializable`1" && i.TypeArguments[0].SpecialType is SpecialType.System_Int32);
        Assert.Empty(result.Compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    internal static (Compilation Input, Compilation Compilation, GeneratorDriver Driver, ImmutableArray<Diagnostic> Diagnostics) Run(string source)
    {
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        IEnumerable<string> references = paths.Where(p =>
                !Path.GetFileName(p).StartsWith("PolyType", StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(p).Equals("System.Formats.Cbor.dll", StringComparison.OrdinalIgnoreCase))
            .Append(typeof(CborWriter).Assembly.Location).Append(typeof(FastPathCborSerializer).Assembly.Location);
        Compilation input = CSharpCompilation.Create("FastPathCborGeneratedTests",
            [CSharpSyntaxTree.ParseText("using PolyType.FastPathCbor;\n" + source, s_parseOptions, cancellationToken: TestContext.Current.CancellationToken)],
            references.Distinct(StringComparer.OrdinalIgnoreCase).Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new CborSourceGenerator().AsSourceGenerator()], parseOptions: s_parseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out Compilation output, out ImmutableArray<Diagnostic> diagnostics,
            TestContext.Current.CancellationToken);
        return (input, output, driver, diagnostics);
    }
}

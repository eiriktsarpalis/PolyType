using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using PolyType.FastPathMessagePack.SourceGenerator;
using Xunit;

namespace PolyType.FastPathMessagePack.Tests;

public static class GeneratorTests
{
    private static readonly CSharpParseOptions s_parseOptions = new(LanguageVersion.Preview);

    [Fact]
    public static void ExpandingGenericRecursionProducesDiagnostic()
    {
        var compilation = CreateCompilation("""
            [GenerateMessagePackFor(typeof(Node<int>))]
            public partial class Witness;
            public class Node<T> { public Node<System.Collections.Generic.List<T>>? Next { get; set; } }
            """);
        var result = Run(compilation).GetRunResult();

        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("FMP001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("maximum traversal depth of 128", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Empty(result.GeneratedTrees);
    }

    [Theory]
    [InlineData("object", "not supported")]
    [InlineData("System.Collections.Generic.List<>", "closed type")]
    public static void UnsupportedContractsProduceDiagnostics(string type, string message)
    {
        var compilation = CreateCompilation($"[GenerateMessagePackFor(typeof({type}))] public partial class Witness;");
        var result = Run(compilation).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("FMP001", diagnostic.Id);
        Assert.Contains(message, diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public static void UnsupportedDynamicMemberProducesDiagnostic()
    {
        var compilation = CreateCompilation("""
            [GenerateMessagePackFor(typeof(Payload))]
            public partial class Witness;
            public sealed class Payload { public dynamic Value { get; set; } = null!; }
            """);
        var result = Run(compilation).GetRunResult();
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("FMP001", diagnostic.Id);
        Assert.Empty(result.GeneratedTrees);
    }

    [Fact]
    public static void UnrelatedEditReusesGeneratedOutputWithoutPolyTypeReference()
    {
        SyntaxTree unrelated = CSharpSyntaxTree.ParseText("internal class Unrelated;", s_parseOptions, cancellationToken: TestContext.Current.CancellationToken);
        var compilation = CreateCompilation("""
            [GenerateMessagePackFor(typeof(Payload))]
            public partial class Witness;
            public sealed class Payload { public int Value { get; set; } }
            """).AddSyntaxTrees(unrelated);
        GeneratorDriver driver = Run(compilation);
        var edited = compilation.ReplaceSyntaxTree(unrelated,
            CSharpSyntaxTree.ParseText("internal class Renamed;", s_parseOptions, cancellationToken: TestContext.Current.CancellationToken));
        driver = driver.RunGeneratorsAndUpdateCompilation(edited, out Compilation consumer, out var diagnostics, TestContext.Current.CancellationToken);

        Assert.Empty(diagnostics);
        Assert.Empty(consumer.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var run = Assert.Single(driver.GetRunResult().Results);
        var outputs = run.TrackedOutputSteps.Values.SelectMany(steps => steps).SelectMany(step => step.Outputs);
        Assert.Contains(outputs, output => output.Reason == IncrementalStepRunReason.Cached);
        Assert.DoesNotContain(outputs, output => output.Reason is IncrementalStepRunReason.New or IncrementalStepRunReason.Modified);
    }

    internal static CSharpCompilation CreateCompilation(string source)
    {
        string[] paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        var references = paths.Where(path => !Path.GetFileName(path).StartsWith("PolyType", StringComparison.OrdinalIgnoreCase))
            .Append(typeof(FastPathMessagePackSerializer).Assembly.Location)
            .Select(path => MetadataReference.CreateFromFile(path));
        return CSharpCompilation.Create("MessagePackConsumer",
            [CSharpSyntaxTree.ParseText("using PolyType.FastPathMessagePack;\n" + source, s_parseOptions)], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    private static GeneratorDriver Run(CSharpCompilation compilation) =>
        CreateDriver().RunGenerators(compilation, TestContext.Current.CancellationToken);

    internal static GeneratorDriver CreateDriver() =>
        CSharpGeneratorDriver.Create([new MessagePackSourceGenerator().AsSourceGenerator()], parseOptions: s_parseOptions,
            driverOptions: new(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
}

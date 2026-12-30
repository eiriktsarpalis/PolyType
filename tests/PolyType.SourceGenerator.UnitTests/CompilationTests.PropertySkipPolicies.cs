using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace PolyType.SourceGenerator.UnitTests;

public static partial class CompilationTests
{
    public const string PropertySkipPolicySource = """
        using PolyType;
        using System.Runtime.Serialization;

        [GenerateShape]
        [DataContract]
        public partial record PolicyRecord(
            [property: DataMember(EmitDefaultValue = false)]
            [property: PropertyShape(Name = "count")]
            int Count = 42)
        {
            [DataMember]
            [PropertyShape(SkipPolicy = typeof(TextPolicy))]
            public string? Text { get; init; } = "initial";

            [DataMember(EmitDefaultValue = false)]
            [PropertyShape(SkipCondition = PropertySkipCondition.Never)]
            public int Never { get; set; }

            [DataMember]
            [PropertyShape(SkipCondition = PropertySkipCondition.WhenWritingDefault)]
            public int Number { get; set; }

            [DataMember]
            [PropertyShape(SkipPolicy = typeof(NumberPolicy))]
            public int Field;
        }

        public sealed class TextPolicy : IPropertySkipPolicy<string>
        {
            public bool ShouldSkipOnWrite(in string? value) => string.IsNullOrEmpty(value);
            public bool ShouldSkipOnRead(in string? value) => string.IsNullOrEmpty(value);
        }

        public struct NumberPolicy : IPropertySkipPolicy<int>
        {
            public bool ShouldSkipOnWrite(in int value) => value < 0;
            public bool ShouldSkipOnRead(in int value) => value < 0;
        }
        """;

    [Fact]
    public static void PropertySkipPolicies_CompileWithoutDiagnostics()
    {
        Compilation compilation = CompilationHelpers.CreateCompilation(PropertySkipPolicySource);
        PolyTypeSourceGeneratorResult result = CompilationHelpers.RunPolyTypeSourceGenerator(compilation);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("SkipCondition = (PropertySkipCondition)100")]
    [InlineData("SkipCondition = PropertySkipCondition.Never, SkipPolicy = typeof(Policy<int>)")]
    [InlineData("SkipPolicy = typeof(Policy<int>), SkipCondition = PropertySkipCondition.Never")]
    [InlineData("SkipCondition = PropertySkipCondition.Always, SkipPolicy = null")]
    [InlineData("SkipPolicy = typeof(object)")]
    [InlineData("SkipPolicy = typeof(int[])")]
    [InlineData("SkipPolicy = typeof(IPropertySkipPolicy<int>)")]
    [InlineData("SkipPolicy = typeof(Policy<object>)")]
    [InlineData("SkipPolicy = typeof(AbstractPolicy)")]
    [InlineData("SkipPolicy = typeof(NoDefaultConstructorPolicy)")]
    public static void PropertySkipPolicies_InvalidConfigurationProducesDiagnostic(string configuration)
    {
        Compilation compilation = CompilationHelpers.CreateCompilation($$"""
            using PolyType;

            [GenerateShape]
            public partial class Data
            {
                [PropertyShape({{configuration}})]
                public int Value { get; set; }
            }

            public class Policy<T> : IPropertySkipPolicy<T>
            {
                public bool ShouldSkipOnWrite(in T? value) => false;
                public bool ShouldSkipOnRead(in T? value) => false;
            }

            public abstract class AbstractPolicy : Policy<int> { }

            public class NoDefaultConstructorPolicy : Policy<int>
            {
                public NoDefaultConstructorPolicy(int ignored) { }
            }
            """);

        PolyTypeSourceGeneratorResult result = CompilationHelpers.RunPolyTypeSourceGenerator(compilation, disableDiagnosticValidation: true);
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("PT0035", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Data.Value", diagnostic.GetMessage());
    }

    [Fact]
    public static void PropertySkipPolicies_UnrelatedEditsReuseEmissionAndPolicyChangesInvalidateIt()
    {
        Compilation compilation = CompilationHelpers.CreateCompilation(PropertySkipPolicySource);
        int emissionCount = 0;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        PolyTypeGenerator generator = new() { OnGeneratingSource = _ => emissionCount++ };
        GeneratorDriver driver = CompilationHelpers.CreatePolyTypeSourceGeneratorDriver(compilation, generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _, cancellationToken);
        Assert.Equal(1, emissionCount);

        SyntaxTree originalTree = compilation.SyntaxTrees.First();
        SyntaxTree unrelatedEdit = originalTree.WithChangedText(SourceText.From(PropertySkipPolicySource + "\npublic class Unrelated { }"));
        compilation = compilation.ReplaceSyntaxTree(originalTree, unrelatedEdit);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _, cancellationToken);
        Assert.Equal(1, emissionCount);
        Assert.Contains(
            driver.GetRunResult().Results.Single().TrackedOutputSteps.Values.SelectMany(steps => steps).SelectMany(step => step.Outputs),
            output => output.Reason is IncrementalStepRunReason.Cached);

        SyntaxTree policyEdit = unrelatedEdit.WithChangedText(SourceText.From(
            unrelatedEdit.GetText(cancellationToken).ToString().Replace("PropertySkipCondition.WhenWritingDefault", "PropertySkipCondition.WhenReading")));
        compilation = compilation.ReplaceSyntaxTree(unrelatedEdit, policyEdit);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out _, cancellationToken);
        Assert.Equal(2, emissionCount);
        Assert.Empty(updated.GetDiagnostics(cancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }

    public const string OpenGenericPropertySkipPolicySource = """
        using PolyType;

        [GenerateShape]
        public partial record GenericPolicyRecord(
            [property: PropertyShape(SkipPolicy = typeof(SkipDefaultPolicy<>))] int Value = 42)
        {
            [PropertyShape(SkipPolicy = typeof(SkipEmptyArrayPolicy<>))]
            public string[]? Tags { get; init; }
        }

        public sealed class SkipDefaultPolicy<T> : IPropertySkipPolicy<T>
        {
            public bool ShouldSkipOnWrite(in T? value) => System.Collections.Generic.EqualityComparer<T>.Default.Equals(value!, default!);
            public bool ShouldSkipOnRead(in T? value) => System.Collections.Generic.EqualityComparer<T>.Default.Equals(value!, default!);
        }

        public struct SkipEmptyArrayPolicy<T> : IPropertySkipPolicy<T[]>
        {
            public bool ShouldSkipOnWrite(in T[]? value) => value is null || value.Length == 0;
            public bool ShouldSkipOnRead(in T[]? value) => value is null || value.Length == 0;
        }
        """;

    [Theory]
    [InlineData("UnboundPolicy<,>", "int", "not bound")]
    [InlineData("ArrayPolicy<>", "int", "do not match")]
    [InlineData("StructPolicy<>", "string", "constraint")]
    [InlineData("ReferencePolicy<>", "int", "constraint")]
    [InlineData("RepeatedPolicy<>", "System.Tuple<int, string>", "do not match")]
    public static void PropertySkipPolicies_UnresolvableOpenGenericPoliciesProduceDiagnostic(string policyType, string propertyType, string expectedReason)
    {
        Compilation compilation = CompilationHelpers.CreateCompilation($$"""
            using PolyType;

            [GenerateShape]
            public partial class Data
            {
                [PropertyShape(SkipPolicy = typeof({{policyType}}))]
                public {{propertyType}} Value { get; set; } = default!;
            }

            public class Policy<T> : IPropertySkipPolicy<T>
            {
                public bool ShouldSkipOnWrite(in T? value) => false;
                public bool ShouldSkipOnRead(in T? value) => false;
            }

            public class UnboundPolicy<T, TUnused> : Policy<T> { }
            public class ArrayPolicy<T> : Policy<T[]> { }
            public class StructPolicy<T> : Policy<T> where T : struct { }
            public class ReferencePolicy<T> : Policy<T> where T : class { }
            public class RepeatedPolicy<T> : Policy<System.Tuple<T, T>> { }
            """);

        PolyTypeSourceGeneratorResult result = CompilationHelpers.RunPolyTypeSourceGenerator(compilation, disableDiagnosticValidation: true);
        Diagnostic diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("PT0035", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(expectedReason, diagnostic.GetMessage());
    }

    [Fact]
    public static void PropertySkipPolicies_OpenGenericPoliciesReuseEmissionUntilPropertyTypeChanges()
    {
        Compilation compilation = CompilationHelpers.CreateCompilation(OpenGenericPropertySkipPolicySource);
        int emissionCount = 0;
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        PolyTypeGenerator generator = new() { OnGeneratingSource = _ => emissionCount++ };
        GeneratorDriver driver = CompilationHelpers.CreatePolyTypeSourceGeneratorDriver(compilation, generator);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation generated, out _, cancellationToken);
        Assert.Empty(generated.GetDiagnostics(cancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
        Assert.Equal(1, emissionCount);

        SyntaxTree originalTree = compilation.SyntaxTrees.First();
        SyntaxTree unrelatedEdit = originalTree.WithChangedText(SourceText.From(OpenGenericPropertySkipPolicySource + "\npublic class Unrelated { }"));
        compilation = compilation.ReplaceSyntaxTree(originalTree, unrelatedEdit);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out _, cancellationToken);
        Assert.Equal(1, emissionCount);

        SyntaxTree propertyEdit = unrelatedEdit.WithChangedText(SourceText.From(
            unrelatedEdit.GetText(cancellationToken).ToString().Replace("int Value", "long Value")));
        compilation = compilation.ReplaceSyntaxTree(unrelatedEdit, propertyEdit);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updated, out _, cancellationToken);
        Assert.Equal(2, emissionCount);
        Assert.Empty(updated.GetDiagnostics(cancellationToken).Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
    }
}

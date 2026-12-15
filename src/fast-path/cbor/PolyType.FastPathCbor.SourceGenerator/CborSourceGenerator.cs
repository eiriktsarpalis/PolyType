using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PolyType.FastPathCbor.SourceGenerator;

/// <summary>Generates direct CBOR traversal from PolyType.Roslyn models.</summary>
[Generator]
public sealed class CborSourceGenerator : IIncrementalGenerator
{
    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var parsed = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is TypeDeclarationSyntax { AttributeLists.Count: > 0 },
                static (ctx, _) => (TypeDeclarationSyntax)ctx.Node)
            .Collect().Combine(context.CompilationProvider)
            .Select(static (input, token) => Parser.Parse(input.Right, input.Left, token));
        var models = parsed.Select(static (result, _) => result.Model).WithTrackingName("FastPathCborModel");
        context.RegisterSourceOutput(models, static (ctx, model) => SourceFormatter.Generate(ctx, model));
        context.RegisterSourceOutput(parsed, static (ctx, result) =>
        {
            foreach (Diagnostic diagnostic in result.Diagnostics)
            {
                ctx.ReportDiagnostic(diagnostic);
            }
        });
    }
}

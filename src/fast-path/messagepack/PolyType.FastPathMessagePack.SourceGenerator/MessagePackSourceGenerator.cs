using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace PolyType.FastPathMessagePack.SourceGenerator;

/// <summary>Generates MessagePack codecs directly from PolyType.Roslyn data models.</summary>
[Generator]
public sealed class MessagePackSourceGenerator : IIncrementalGenerator
{
    private static readonly DiagnosticDescriptor s_unsupported = new(
        "FMP001", "Unsupported MessagePack contract", "{0}", "FastPathMessagePack", DiagnosticSeverity.Error, isEnabledByDefault: true);

    /// <inheritdoc/>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var parsed = context.SyntaxProvider.ForAttributeWithMetadataName(
            "PolyType.FastPathMessagePack.GenerateMessagePackForAttribute",
            static (node, _) => node is TypeDeclarationSyntax,
            static (context, token) => Parser.Parse(context, token));

        var models = parsed.Where(static result => result.Model is not null)
            .Select(static (result, _) => result.Model!)
            .WithTrackingName("FastPathMessagePackModel");
        var generation = models.Collect().Select(static (witnesses, token) => Parser.Combine(witnesses, token));
        context.RegisterSourceOutput(generation.SelectMany(static (model, _) => model.Codecs), Emitter.EmitConverter);
        context.RegisterSourceOutput(generation.SelectMany(static (model, _) => model.Roots), Emitter.EmitRoot);
        context.RegisterSourceOutput(parsed, static (context, result) =>
        {
            if (result.Error is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(s_unsupported, result.Location, result.Error));
            }
        });
    }
}

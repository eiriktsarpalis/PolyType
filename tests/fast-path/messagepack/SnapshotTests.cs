using Microsoft.CodeAnalysis;
using Xunit;

namespace PolyType.FastPathMessagePack.Tests;

public static class SnapshotTests
{
    private const string ProjectFileName = "PolyType.FastPathMessagePack.Tests.csproj";
    private const string UpdateCommand = "dotnet msbuild tests/fast-path/messagepack/" + ProjectFileName + " -t:UpdateSnapshots";
    private static readonly string s_snapshotsDirectory = GetSnapshotsDirectory();
    private static readonly bool s_updateSnapshots = Environment.GetEnvironmentVariable("POLYTYPE_UPDATE_SNAPSHOTS") is "true" or "1";

    public static IEnumerable<object[]> GetTestCases()
    {
        yield return ["ScalarRoots", """
            namespace TestNamespace;

            [GenerateMessagePackFor(typeof(int))]
            [GenerateMessagePackFor(typeof(int?))]
            [GenerateMessagePackFor(typeof(string))]
            [GenerateMessagePackFor(typeof(byte[]))]
            public partial class Witness;
            """];
        yield return ["MutableObject", """
            using System.Text.Json.Serialization;

            namespace TestNamespace;

            [GenerateMessagePackFor(typeof(Reading))]
            public partial class Witness;

            public sealed class Reading
            {
                public int Id { get; set; } = 42;
                [JsonPropertyName("total-for-\u6771\u4eac-and-a-very-long-property-name")]
                public long Total { get; set; }
                public bool Active { get; set; }
                public string Text { get; set; } = "";
            }
            """];
        yield return ["ConstructorBoundRecord", """
            namespace TestNamespace;

            [GenerateMessagePackFor(typeof(Entry))]
            public partial class Witness;

            public readonly record struct Entry(int Id, Status Status, string? Name);
            public enum Status : ushort { None, Active }
            """];
        yield return ["RecursiveCollections", """
            using System.Collections.Generic;

            namespace TestNamespace;

            [GenerateMessagePackFor(typeof(Node))]
            public partial class Witness;

            public sealed class Node
            {
                public Node? Next { get; set; }
                public List<Node>? Children { get; set; }
                public Dictionary<string, int[][]>? Buckets { get; set; }
            }
            """];
        yield return ["SharedConvertersAndConflictingNames", """
            using System.Text.Json.Serialization;

            namespace A.B
            {
                [GenerateMessagePackFor(typeof(Payload))]
                [GenerateMessagePackFor(typeof(A_B.Payload))]
                public partial class Witness;

                public sealed record Payload([property: JsonPropertyName("wire-event")] int @event);
            }

            namespace A_B
            {
                [GenerateMessagePackFor(typeof(Payload))]
                public partial class Witness;

                public sealed record Payload(int Id);
            }
            """];
    }

    [Theory]
    [MemberData(nameof(GetTestCases))]
    public static void SourceGeneratorOutputMatchesBaseline(string testCaseName, string source)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        GeneratorDriver driver = GeneratorTests.CreateDriver().RunGeneratorsAndUpdateCompilation(
            GeneratorTests.CreateCompilation(source), out Compilation compilation, out var diagnostics, cancellationToken);
        Assert.Empty(diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Empty(compilation.GetDiagnostics(cancellationToken).Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));

        GeneratedSourceResult[] generated = driver.GetRunResult().Results.Single().GeneratedSources
            .OrderBy(item => item.HintName, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(generated);
        string caseDirectory = Path.Combine(s_snapshotsDirectory, testCaseName);

        if (s_updateSnapshots)
        {
            Directory.CreateDirectory(caseDirectory);
            foreach (string file in Directory.GetFiles(caseDirectory, "*.g.cs.txt"))
            {
                File.Delete(file);
            }

            foreach (GeneratedSourceResult item in generated)
            {
                File.WriteAllText(Path.Combine(caseDirectory, item.HintName + ".txt"), Normalize(item.SourceText.ToString()));
            }

            return;
        }

        Assert.True(Directory.Exists(caseDirectory),
            $"Snapshot directory '{caseDirectory}' not found. Run '{UpdateCommand}' to generate baselines.");
        string[] expectedFiles = Directory.GetFiles(caseDirectory, "*.g.cs.txt").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedFiles.Select(Path.GetFileName), generated.Select(item => item.HintName + ".txt"));
        for (int i = 0; i < generated.Length; i++)
        {
            Assert.Equal(Normalize(File.ReadAllText(expectedFiles[i])), Normalize(generated[i].SourceText.ToString()));
        }
    }

    private static string Normalize(string source) => source.Replace("\r\n", "\n");

    private static string GetSnapshotsDirectory()
    {
        for (string? directory = AppContext.BaseDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, ProjectFileName)))
            {
                return Path.Combine(directory, "Snapshots");
            }
        }

        throw new DirectoryNotFoundException($"Could not find '{ProjectFileName}' above '{AppContext.BaseDirectory}'.");
    }
}

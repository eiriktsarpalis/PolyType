using Microsoft.CodeAnalysis;
using System.Reflection;
using Xunit;

namespace PolyType.FastPathCbor.Tests;

public static class SnapshotTests
{
    private static readonly string SnapshotsDirectory = GetSnapshotsDirectory();
    private static readonly bool UpdateSnapshots = Environment.GetEnvironmentVariable("POLYTYPE_UPDATE_SNAPSHOTS") is "true" or "1";
    private const string UpdateCommand = @"dotnet msbuild tests\fast-path\cbor\PolyType.FastPathCbor.Tests.csproj -t:UpdateSnapshots";

    public static IEnumerable<object[]> GetTestCases()
    {
        yield return ["ScalarsAndNullable", """
            using System;
            using System.Numerics;

            [GenerateCborFor<int>]
            [GenerateCborFor<string>]
            [GenerateCborFor<byte[]>]
            [GenerateCborFor<Guid>]
            [GenerateCborFor<BigInteger>]
            [GenerateCborFor<int?>]
            public partial class Witness;
            """];
        yield return ["Object", """
            [GenerateCbor]
            public partial class Person
            {
                public Person(int id, string name = "default") => (Id, Name) = (id, name);
                public int Id { get; }
                public string Name { get; }
                public bool? IsActive { get; set; }
            }
            """];
        yield return ["RecordAndEnum", """
            [GenerateCbor]
            public partial record Person(string Name, Status Status);
            public enum Status { None, Active, Complete }
            """];
        yield return ["Struct", """
            [GenerateCbor]
            public partial struct Point
            {
                public double X { get; set; }
                public double Y { get; set; }
            }
            """];
        yield return ["Collections", """
            using System.Collections.Generic;

            [GenerateCborFor<int[][]>]
            [GenerateCborFor<List<string>>]
            [GenerateCborFor<Dictionary<int, List<string>>>]
            public partial struct Witness;
            """];
        yield return ["RecursiveObject", """
            using System.Collections.Generic;

            [GenerateCbor]
            public partial class Node
            {
                public int Value { get; set; }
                public Node? Next { get; set; }
                public List<Node>? Children { get; set; }
            }
            """];
        yield return ["NestedWitness", """
            public partial class Outer
            {
                [GenerateCborFor<Person>]
                public readonly partial struct Witness;
            }

            public record Person(int Id, string Name);
            """];
        yield return ["ConflictingNames", """
            namespace A.B
            {
                public record Payload(int Value);

                [GenerateCborFor<Payload>]
                public partial class Witness;
            }

            namespace A_B
            {
                public record Payload(int Value);

                [GenerateCborFor<Payload>]
                public partial class Witness;
            }
            """];
    }

    [Theory]
    [MemberData(nameof(GetTestCases))]
    public static void SourceGeneratorOutputMatchesBaseline(string testCaseName, string source)
    {
        var result = GeneratorTests.Run(source);
        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Empty(result.Compilation.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));

        GeneratedSourceResult[] generated = result.Driver.GetRunResult().Results.Single().GeneratedSources
            .OrderBy(s => s.HintName, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(generated);
        string caseDirectory = Path.Combine(SnapshotsDirectory, $"{GetMetadata("TargetFramework")}-{GetMetadata("Configuration")}", testCaseName);

        if (UpdateSnapshots)
        {
            Directory.CreateDirectory(caseDirectory);
            foreach (string file in Directory.GetFiles(caseDirectory, "*.g.cs.txt"))
            {
                File.Delete(file);
            }

            foreach (GeneratedSourceResult item in generated)
            {
                File.WriteAllText(Path.Combine(caseDirectory, item.HintName + ".txt"),
                    Normalize(item.SourceText.ToString()).Replace("\n", Environment.NewLine));
            }

            return;
        }

        Assert.True(Directory.Exists(caseDirectory),
            $"Snapshot directory '{caseDirectory}' not found. Run '{UpdateCommand}' to generate baselines.");
        string[] expectedFiles = Directory.GetFiles(caseDirectory, "*.g.cs.txt")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedFiles.Select(Path.GetFileName), generated.Select(s => s.HintName + ".txt"));
        for (int i = 0; i < generated.Length; i++)
        {
            Assert.Equal(Normalize(File.ReadAllText(expectedFiles[i])), Normalize(generated[i].SourceText.ToString()));
        }
    }

    private static string Normalize(string source) => source.Replace("\r\n", "\n");

    private static string GetMetadata(string key) => typeof(SnapshotTests).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;

    private static string GetSnapshotsDirectory()
    {
        string assemblyDirectory = Path.GetDirectoryName(typeof(SnapshotTests).Assembly.Location)!;
        for (string? directory = assemblyDirectory; directory is not null; directory = Path.GetDirectoryName(directory))
        {
            if (File.Exists(Path.Combine(directory, "PolyType.FastPathCbor.Tests.csproj")))
            {
                return Path.Combine(directory, "Snapshots");
            }
        }

        return Path.Combine(assemblyDirectory, "..", "..", "..", "..", "Snapshots");
    }
}

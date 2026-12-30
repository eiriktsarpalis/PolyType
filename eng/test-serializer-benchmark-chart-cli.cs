using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string root = Directory.GetCurrentDirectory();
string script = Path.Combine(root, "eng", "generate-serializer-benchmark-charts.cs");
JsonObject original = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "docs", "images", "performance", "results.json")))!.AsObject();
string scratch = Path.Combine(Path.GetTempPath(), $"polytype-chart-tests-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
try
{
    TestJson(Directory.CreateDirectory(Path.Combine(scratch, "json")).FullName);
    TestCbor(Directory.CreateDirectory(Path.Combine(scratch, "cbor")).FullName);
    TestMessagePack(Directory.CreateDirectory(Path.Combine(scratch, "messagepack")).FullName);
}
finally
{
    Directory.Delete(scratch, recursive: true);
}

void TestJson(string directory)
{
    string output = Path.Combine(directory, "output");
    string measuredOn = original["measured_on"]!.GetValue<string>();
    Run(original, directory, "json", expectSuccess: true, measuredOn);
    JsonNode regenerated = JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))!;
    Check(JsonNode.DeepEquals(original, regenerated), "Regeneration changed measurement data.");
    Check(Directory.GetFiles(output, "*.svg").Length == 8, "Expected eight charts.");
    foreach (string file in Directory.GetFiles(output, "*.svg"))
    {
        XElement chart = XElement.Load(file);
        XNamespace ns = "http://www.w3.org/2000/svg";
        Check((string?)chart.Attribute("role") == "img", "Missing accessible image role.");
        XElement[] bars = chart.Element(ns + "g")!.Elements(ns + "rect").ToArray();
        int scenarios = file.Contains("collections", StringComparison.Ordinal) ? 3 : 2;
        int methods = Path.GetFileName(file).StartsWith("serialize", StringComparison.Ordinal) ? 6 : 5;
        Check(bars.Length == scenarios * methods, "Incorrect bar count.");
        Check(bars.All(b => double.Parse(b.Attribute("width")!.Value, CultureInfo.InvariantCulture) > 0), "Invalid bar width.");
        Check(chart.Descendants(ns + "text").Count(label => label.Value == "PolyType fast path") == scenarios,
            "Missing PolyType fast path benchmark label.");
        string committed = Path.Combine(root, "docs", "images", "performance", Path.GetFileName(file));
        Check(File.ReadAllText(file) == File.ReadAllText(committed), $"Chart differs: {file}");
    }
    Console.WriteLine("PASS: complete dataset, preserved measurements, and eight reproducible SVG charts");

    JsonObject synthetic = original.DeepClone().AsObject();
    foreach (JsonNode? node in synthetic["benchmarks"]!.AsArray())
    {
        node!["statistics"] = new JsonObject
        {
            ["N"] = 3,
            ["OriginalValues"] = new JsonArray(99, 100, 101),
            ["Mean"] = 100,
            ["StandardError"] = 1,
            ["StandardDeviation"] = 1,
            ["ConfidenceInterval"] = new JsonObject { ["Lower"] = 90, ["Upper"] = 110 },
        };
        node["allocated_bytes"] = 0;
    }

    Run(synthetic, directory, "json", expectSuccess: true, measuredOn);
    foreach (string file in Directory.GetFiles(output, "*.svg"))
    {
        Check(File.ReadAllText(file).Contains("1.00x | 100.00 ns | 0 B", StringComparison.Ordinal), "Missing synthetic measurement label.");
    }
    Console.WriteLine("PASS: synthetic measurements produce expected labels");

    foreach (string kind in new[] { "missing", "missing-fast-path-json", "duplicate", "unknown", "null-statistics", "few-iterations", "zero-mean", "negative-error", "infinite-mean", "infinite-error", "negative-allocation", "missing-host", "missing-date" })
    {
        JsonObject data = original.DeepClone().AsObject();
        JsonArray benchmarks = data["benchmarks"]!.AsArray();
        switch (kind)
        {
            case "missing": benchmarks.RemoveAt(benchmarks.Count - 1); break;
            case "missing-fast-path-json":
                for (int i = benchmarks.Count - 1; i >= 0; i--)
                {
                    if (benchmarks[i]!["method"]!.GetValue<string>() == "PolyTypeFastPath")
                    {
                        benchmarks.RemoveAt(i);
                    }
                }
                break;
            case "duplicate": benchmarks.Add(benchmarks[0]!.DeepClone()); break;
            case "unknown": benchmarks[0]!["scenario"] = "Unknown"; break;
            case "null-statistics": benchmarks[0]!["statistics"] = null; break;
            case "few-iterations": benchmarks[0]!["statistics"]!["N"] = 2; break;
            case "zero-mean": benchmarks[0]!["statistics"]!["Mean"] = 0; break;
            case "negative-error": benchmarks[0]!["statistics"]!["StandardError"] = -1; break;
            case "infinite-mean": benchmarks[0]!["statistics"]!["Mean"] = JsonNode.Parse("1e999"); break;
            case "infinite-error": benchmarks[0]!["statistics"]!["StandardError"] = JsonNode.Parse("1e999"); break;
            case "negative-allocation": benchmarks[0]!["allocated_bytes"] = -1; break;
            case "missing-host": data["host"] = null; break;
            case "missing-date": data["measured_on"] = ""; break;
        }

        Run(data, directory, "json", expectSuccess: false, measuredOn);
        Console.WriteLine($"PASS: rejects {kind}");
    }

    string reports = Path.Combine(directory, "reports");
    Directory.CreateDirectory(reports);
    JsonArray exported = [];
    foreach (JsonNode? node in original["benchmarks"]!.AsArray())
    {
        JsonNode record = node!;
        JsonObject benchmark = new()
        {
            ["Type"] = $"Json{record["operation"]!.GetValue<string>()}Benchmark<{record["scenario"]!.GetValue<string>()}, JsonBenchmarkWitness>",
            ["Method"] = $"{record["operation"]!.GetValue<string>()}_{record["method"]!.GetValue<string>()}",
            ["DisplayInfo"] = record["job"]!.DeepClone(),
            ["Statistics"] = record["statistics"]!.DeepClone(),
            ["Memory"] = new JsonObject { ["BytesAllocatedPerOperation"] = record["allocated_bytes"]!.DeepClone() },
        };
        exported.Add((JsonNode)benchmark);
    }

    JsonObject report = new() { ["HostEnvironmentInfo"] = original["host"]!.DeepClone(), ["Benchmarks"] = exported };
    File.WriteAllText(Path.Combine(reports, "test-report-full-compressed.json"), report.ToJsonString());
    Execute(reports, output, "json", expectSuccess: true, measuredOn);
    Check(JsonNode.DeepEquals(original, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))), "BDN import changed measurements or environment.");
    foreach (JsonNode? node in exported)
    {
        string type = node!["Type"]!.GetValue<string>();
        node["Type"] = type.Replace(", JsonBenchmarkWitness>", ">", StringComparison.Ordinal);
    }
    File.WriteAllText(Path.Combine(reports, "test-report-full-compressed.json"), report.ToJsonString());
    Execute(reports, output, "json", expectSuccess: true, measuredOn);
    Check(JsonNode.DeepEquals(original, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))), "Legacy generic benchmark names changed imported measurements.");

    report["HostEnvironmentInfo"] = new JsonObject { ["ProcessorName"] = "different" };
    File.WriteAllText(Path.Combine(reports, "other-report-full-compressed.json"), report.ToJsonString());
    Execute(reports, output, "json", expectSuccess: false, measuredOn);
    Console.WriteLine("PASS: BDN import preserves samples and rejects inconsistent environments");
}

void TestCbor(string directory)
{
    JsonObject data = original.DeepClone().AsObject();
    data["includes_cbor"] = true;
    JsonArray benchmarks = data["benchmarks"]!.AsArray();
    foreach (JsonNode node in benchmarks.ToArray()!)
    {
        node["statistics"]!["Mean"] = 100;
        node["statistics"]!["StandardError"] = 1;
        node["allocated_bytes"] = 0;
        string method = node["method"]!.GetValue<string>();
        string? cbor = method switch
        {
            "PolyTypeReflection" => "CborReflection",
            "PolyTypeSourceGen" => "CborSourceGen",
            "PolyTypeFastPath" => "CborFastPath",
            _ => null,
        };
        if (cbor is not null)
        {
            JsonNode synthetic = node.DeepClone();
            synthetic["method"] = cbor;
            benchmarks.Add(synthetic);
        }
    }

    string output = Path.Combine(directory, "output");
    Run(data, directory, "cbor", expectSuccess: true);
    JsonObject cborData = data.DeepClone().AsObject();
    cborData.Remove("includes_cbor");
    JsonArray cborBenchmarks = cborData["benchmarks"]!.AsArray();
    for (int i = cborBenchmarks.Count - 1; i >= 0; i--)
    {
        if (!cborBenchmarks[i]!["method"]!.GetValue<string>().StartsWith("Cbor", StringComparison.Ordinal))
        {
            cborBenchmarks.RemoveAt(i);
        }
    }

    Check(cborBenchmarks.Count == 54, "Expected only the 54 CBOR measurements.");
    Check(JsonNode.DeepEquals(cborData, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))),
        "Published data contains measurements outside the selected target.");
    Run(cborData, directory, "cbor", expectSuccess: true);
    Check(JsonNode.DeepEquals(cborData, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))),
        "Could not regenerate charts from the standalone CBOR dataset.");
    Check(Directory.GetFiles(output, "*.svg").Length == 4, "Expected four group charts.");
    foreach (string file in Directory.GetFiles(output, "*.svg"))
    {
        XElement chart = XElement.Load(file);
        XNamespace ns = "http://www.w3.org/2000/svg";
        Check((string?)chart.Attribute("role") == "img", "Missing accessible role.");
        XElement[] labels = chart.Descendants(ns + "text").ToArray();
        double X(XElement label) => double.Parse(label.Attribute("x")!.Value, CultureInfo.InvariantCulture);
        double split = (double)chart.Attribute("width")! / 2;
        Check(X(labels.Single(l => l.Value == "Serialization")) < split &&
            X(labels.Single(l => l.Value == "Deserialization")) > split, "Missing side-by-side operation panels.");
        Check(!chart.Value.Contains("PolyType", StringComparison.OrdinalIgnoreCase), "Unexpected branding in chart.");
        Check(!chart.Value.Contains("JSON", StringComparison.OrdinalIgnoreCase), "Chart contains data from another format.");
        int scenarios = Path.GetFileNameWithoutExtension(file) switch
        {
            "collections" => 3,
            _ => 2,
        };
        XElement[] bars = chart.Element(ns + "g")!.Elements(ns + "rect").ToArray();
        Check(bars.Length == scenarios * 6, "Incorrect CBOR bar count.");
        Check(bars.All(b => double.Parse(b.Attribute("width")!.Value, CultureInfo.InvariantCulture) > 0), "Invalid bar width.");
        foreach (bool rightPanel in new[] { false, true })
        {
            XElement[] panel = labels.Where(l => (X(l) > split) == rightPanel).ToArray();
            Check(panel.Count(l => l.Value == "Example reflection") == scenarios &&
                panel.Count(l => l.Value == "Example source-gen") == scenarios &&
                panel.Count(l => l.Value == "Fast-path CBOR") == scenarios, "Missing CBOR implementation labels.");
            Check(panel.Count(l => l.Value == "1.00x | 100.00 ns | 0 B") == scenarios * 3, "Missing CBOR measurement labels.");
        }
    }

    Console.WriteLine("PASS: 54 standalone CBOR measurements preserved in four group charts");
    foreach (string kind in new[] { "missing-target", "invalid-target", "missing-cbor", "duplicate", "unknown-method" })
    {
        JsonObject invalid = data.DeepClone().AsObject();
        JsonArray cases = invalid["benchmarks"]!.AsArray();
        string? target = "cbor";
        switch (kind)
        {
            case "missing-target": target = null; break;
            case "invalid-target": target = "xml"; break;
            case "missing-cbor": cases.RemoveAt(cases.Count - 1); break;
            case "duplicate": cases.Add(cases[^1]!.DeepClone()); break;
            case "unknown-method": cases[^1]!["method"] = "Unknown"; break;
        }

        Run(invalid, directory, target, expectSuccess: false);
        Console.WriteLine($"PASS: rejects {kind}");
    }
}

void TestMessagePack(string directory)
{
    const string Target = "messagepack", MethodPrefix = "MessagePack";
    string published = Path.Combine(root, "docs", "images", "performance-messagepack");
    string output = Path.Combine(directory, "output");
    JsonObject data = JsonNode.Parse(File.ReadAllText(Path.Combine(published, "results.json")))!.AsObject();
    JsonArray cases = data["benchmarks"]!.AsArray();
    Check(cases.Count == 72, "Expected 72 MessagePack measurements.");
    string date = data["measured_on"]!.GetValue<string>();
    JsonObject mixed = data.DeepClone().AsObject();
    mixed["benchmarks"]!.AsArray().Add(original["benchmarks"]![0]!.DeepClone());
    Run(mixed, directory, Target, expectSuccess: true);
    Check(JsonNode.DeepEquals(data, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))),
        "Normalized input did not preserve the MessagePack measurements.");

    string[] methods = ["PolyType fast path", "PolyType shapes", "Nerdbank.MessagePack", "MessagePack-CSharp v4"];
    string[] charts = Directory.GetFiles(output, "*.svg");
    Check(charts.Length == 4, "Expected four MessagePack charts.");
    foreach (string file in charts)
    {
        XElement chart = XElement.Load(file);
        XNamespace ns = "http://www.w3.org/2000/svg";
        XElement[] labels = chart.Descendants(ns + "text").ToArray();
        double split = (double)chart.Attribute("width")! / 2;
        foreach (bool rightPanel in new[] { false, true })
        {
            XElement[] panel = labels.Where(l => ((double)l.Attribute("x")! > split) == rightPanel).ToArray();
            Check(panel.Any(l => l.Value == (rightPanel ? "Deserialization" : "Serialization")),
                "Missing MessagePack operation panel.");
            XElement[] methodLabels = panel.Where(l => methods.Contains(l.Value)).ToArray();
            int scenarios = Path.GetFileName(file) == "pocos.svg" ? 3 : 2;
            Check(methodLabels.Select(l => l.Value).SequenceEqual(Enumerable.Range(0, scenarios).SelectMany(_ => methods)),
                "Incorrect MessagePack chart method order.");
            foreach (XElement baseline in methodLabels.Where(l => l.Value == methods[0]))
            {
                Check(panel.Any(l => l.Attribute("y")!.Value == baseline.Attribute("y")!.Value &&
                    l.Value.StartsWith("1.00x |", StringComparison.Ordinal)), "Fast-path baseline is not 1.00x.");
            }
        }

        Check(File.ReadAllText(file) == File.ReadAllText(Path.Combine(published, Path.GetFileName(file))),
            $"MessagePack chart differs: {file}");
    }

    JsonArray exported = [];
    foreach (JsonNode? node in cases)
    {
        JsonNode record = node!;
        string suffix = record["operation"]!.GetValue<string>() == "Serialize" ? "Owned" : "Read";
        JsonObject benchmark = new()
        {
            ["Type"] = $"MessagePackBenchmark<{record["scenario"]!.GetValue<string>()}, MessagePackBenchmarkWitness>",
            ["Method"] = record["method"]!.GetValue<string>()[MethodPrefix.Length..] + suffix,
            ["DisplayInfo"] = record["job"]!.DeepClone(),
            ["Statistics"] = record["statistics"]!.DeepClone(),
            ["Memory"] = new JsonObject { ["BytesAllocatedPerOperation"] = record["allocated_bytes"]!.DeepClone() },
        };
        exported.Add((JsonNode)benchmark);
    }

    string reports = Directory.CreateDirectory(Path.Combine(directory, "reports")).FullName;
    JsonObject report = new() { ["HostEnvironmentInfo"] = data["host"]!.DeepClone(), ["Benchmarks"] = exported };
    File.WriteAllText(Path.Combine(reports, "test-report-full-compressed.json"), report.ToJsonString());
    Execute(reports, output, Target, expectSuccess: true, date);
    Check(JsonNode.DeepEquals(data, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))),
        "MessagePack BDN import changed measurements or environment.");

    cases.RemoveAt(cases.Count - 1);
    Run(data, directory, Target, expectSuccess: false);
    Console.WriteLine("PASS: MessagePack import, format filtering, complete matrix, and reproducible fast-path baseline charts");
}

void Run(JsonObject data, string directory, string? target, bool expectSuccess, string? measuredOn = null)
{
    string path = Path.Combine(directory, "input.json");
    File.WriteAllText(path, data.ToJsonString());
    Execute(path, Path.Combine(directory, "output"), target, expectSuccess, measuredOn);
}

void Execute(string source, string output, string? target, bool expectSuccess, string? measuredOn)
{
    ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
    List<string> arguments = ["run", "--file", script, "--", source];
    if (target is not null)
    {
        arguments.AddRange(["--target", target]);
    }

    arguments.AddRange(["--output", output]);
    if (measuredOn is not null)
    {
        arguments.AddRange(["--date", measuredOn]);
    }

    foreach (string argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start chart app.");
    Task<string> stdout = process.StandardOutput.ReadToEndAsync();
    Task<string> stderr = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    string diagnostics = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
    Check((process.ExitCode == 0) == expectSuccess, $"Unexpected exit code {process.ExitCode}: {diagnostics}");
    if (!expectSuccess)
    {
        string expectedException = target is null or "xml" ? "ArgumentException" : "InvalidDataException";
        Check(diagnostics.Contains(expectedException, StringComparison.Ordinal), $"Expected {expectedException}, not another failure: {diagnostics}");
    }
}

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

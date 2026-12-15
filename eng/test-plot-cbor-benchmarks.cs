using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
string root = Directory.GetCurrentDirectory();
JsonObject data = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "docs/images/performance/results.json")))!.AsObject();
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
        synthetic["statistics"]!["Mean"] = 100;
        synthetic["statistics"]!["StandardError"] = 1;
        synthetic["allocated_bytes"] = 0;
        benchmarks.Add(synthetic);
    }
}

string scratch = Path.Combine(Path.GetTempPath(), $"polytype-cbor-chart-tests-{Guid.NewGuid():N}");
Directory.CreateDirectory(scratch);
try
{
    string output = Path.Combine(scratch, "output");
    Run(data, success: true);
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
    Run(cborData, success: true);
    Check(JsonNode.DeepEquals(cborData, JsonNode.Parse(File.ReadAllText(Path.Combine(output, "results.json")))),
        "Could not regenerate charts from the standalone CBOR dataset.");
    Check(Directory.GetFiles(output, "*.svg").Length == 5 && File.Exists(Path.Combine(output, "full-suite.svg")),
        "Expected the full-suite chart and four group charts.");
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
            "full-suite" => 9,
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

    Console.WriteLine("PASS: 54 standalone CBOR measurements preserved in the full-suite and four group charts");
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

        Run(invalid, success: false, target);
        Console.WriteLine($"PASS: rejects {kind}");
    }

    void Run(JsonObject input, bool success, string? target = "cbor")
    {
        string path = Path.Combine(scratch, "input.json");
        File.WriteAllText(path, input.ToJsonString());
        ProcessStartInfo start = new("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        List<string> arguments = ["run", "--file", Path.Combine(root, "eng/plot-json-benchmarks.cs"), "--", path];
        if (target is not null)
        {
            arguments.AddRange(["--target", target]);
        }

        arguments.AddRange(["--output", output]);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Could not start chart app.");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        string diagnostics = stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult();
        Check((process.ExitCode == 0) == success, diagnostics);
        if (!success)
        {
            string expectedException = target is null or "xml" ? "ArgumentException" : "InvalidDataException";
            Check(diagnostics.Contains(expectedException, StringComparison.Ordinal), diagnostics);
        }
    }
}
finally
{
    Directory.Delete(scratch, recursive: true);
}

static void Check(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

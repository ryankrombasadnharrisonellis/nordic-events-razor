using System.Text.Json;
using System.Text.Json.Nodes;
using NordicEvents.Web.Data;
using NordicEvents.Web.Lib;
using NordicEvents.Web.Planning;

namespace NordicEvents.Tests;

// The C# PlanCalculator must give exactly what the Node app's computePlan gives. Each fixture holds a demo event
// as the Node app loads it and the plan Node worked out from it (tools/parity/plan-fixtures.mjs). Every field of
// the plan is compared: numbers to within a millionth, text and warnings exactly.
public class PlanParityTests
{
    public static IEnumerable<object[]> Fixtures() =>
        Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "*.json").Order().Select(f => new object[] { Path.GetFileNameWithoutExtension(f) });

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PlanMatchesTheNodeApp(string fixture)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", fixture + ".json")))!;
        var today = root["today"]!.GetValue<DateTime>().ToUniversalTime();
        var ev = root["event"]!.Deserialize<Event>(Json.Options)!;
        var expected = root["plan"]!;

        var actual = JsonSerializer.SerializeToNode(PlanCalculator.Compute(ev, today), Json.Options)!;

        var diffs = new List<string>();
        Compare(expected, actual, "plan", diffs);
        Assert.True(diffs.Count == 0, $"{diffs.Count} differences from the Node app:\n" + string.Join("\n", diffs.Take(25)));
    }

    // Guard against a comparison that can never fail: change one input and the differences must show
    [Fact]
    public void ADifferentInputIsCaught()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "nordic-conference-copenhagen-2027.json")))!;
        var ev = root["event"]!.Deserialize<Event>(Json.Options)!;
        ev.VatRate = 0.5m;
        ev.Attendees.RemoveAt(0);
        var actual = JsonSerializer.SerializeToNode(PlanCalculator.Compute(ev, root["today"]!.GetValue<DateTime>().ToUniversalTime()), Json.Options);
        var diffs = new List<string>();
        Compare(root["plan"], actual, "plan", diffs);
        Assert.Contains(diffs, d => d.Contains("budget.lines") && d.Contains("vat"));
        Assert.Contains(diffs, d => d.StartsWith("plan.delegates") || d.StartsWith("plan.overview.registered"));
    }

    private static void Compare(JsonNode? want, JsonNode? got, string path, List<string> diffs)
    {
        if (want is null) { if (got is not null && got.GetValueKind() != JsonValueKind.Null) diffs.Add($"{path}: Node has nothing, C# has {got.ToJsonString()}"); return; }
        if (got is null) { diffs.Add($"{path}: missing in C# (Node: {Short(want)})"); return; }
        switch (want)
        {
            case JsonObject wo:
                if (got is not JsonObject go) { diffs.Add($"{path}: Node object, C# {got.GetValueKind()}"); return; }
                foreach (var (k, v) in wo) Compare(v, go[k], $"{path}.{k}", diffs);
                foreach (var (k, v) in go) if (!wo.ContainsKey(k) && v is not null && v.GetValueKind() != JsonValueKind.Null) diffs.Add($"{path}.{k}: only in C# ({Short(v)})");
                break;
            case JsonArray wa:
                if (got is not JsonArray ga) { diffs.Add($"{path}: Node array, C# {got.GetValueKind()}"); return; }
                if (wa.Count != ga.Count) { diffs.Add($"{path}: {wa.Count} items in Node, {ga.Count} in C#"); return; }
                // Budget lines entered by hand come back from the database in no fixed order: match them by id
                var (ws, gs) = path.EndsWith("budget.lines") ? (wa.OrderBy(x => (string?)x!["id"]).ToList(), ga.OrderBy(x => (string?)x!["id"]).ToList()) : (wa.ToList(), ga.ToList());
                for (var i = 0; i < ws.Count; i++) Compare(ws[i], gs[i], $"{path}[{i}]", diffs);
                break;
            default:
                var kind = want.GetValueKind();
                if (kind == JsonValueKind.Number)
                {
                    if (got.GetValueKind() != JsonValueKind.Number) { diffs.Add($"{path}: Node {want}, C# {Short(got)}"); return; }
                    double w = want.GetValue<double>(), g = got.GetValue<double>();
                    if (Math.Abs(w - g) > 1e-6 * Math.Max(1, Math.Abs(w))) diffs.Add($"{path}: Node {w}, C# {g}");
                }
                else if (want.ToJsonString() != got.ToJsonString()) diffs.Add($"{path}: Node {want.ToJsonString()}, C# {got.ToJsonString()}");
                break;
        }
    }

    private static string Short(JsonNode n) { var s = n.ToJsonString(); return s.Length > 80 ? s[..80] + "…" : s; }
}

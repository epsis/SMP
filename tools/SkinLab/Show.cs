using System.Text.Json.Nodes;
namespace SkinLab;

/// <summary>"SkinLab show &lt;run&gt; &lt;part of a skin's name&gt;": everything measured about a skin, as plain text.</summary>
static class Show
{
    public static void Print(string run, string skin)
    {
        foreach (var d in Directory.GetDirectories(Path.Combine(run, "skins"), "*" + skin + "*"))
        {
            var r = JsonNode.Parse(File.ReadAllText(Path.Combine(d, "result.json")))!; string J(JsonNode? a, string by = ", ") => a is JsonArray l ? string.Join(by, l.Select(x => x is JsonArray y ? string.Join(":", y.Select(z => z?.ToString())) : x?.ToString())) : a?.ToString() ?? "";
            Console.WriteLine($"# {r["name"]} start: {r["start"]?["seen"]} closed={r["start"]?["closedItself"]} {r["failed"]} {J(r["notes"], " | ")}");
            foreach (var v in r["views"]?.AsArray() ?? [])
            {
                Console.WriteLine($"== {v!["id"]} {v["w"]}x{v["h"]} ready {v["readyMs"]} ms, handlers {v["handlersRun"]}/{v["handlers"]}, {v["failed"]} {(v["handedOver"]?.GetValue<bool>() == true ? "handed over" : "")} {v["labError"]} {(v["outOfTime"] != null ? "OUT OF TIME" : "")}");
                foreach (var c in v["controls"]?.AsArray() ?? []) { var code = c!["code"]?.ToString() ?? ""; Console.WriteLine($"  [{c["out"]}] {c["el"]} '{c["label"]}' {J(c["did"])} | {J(c["stubs"])} {c["error"]} {c["why"]} {c["by"]} :: {code[..Math.Min(130, code.Length)]}"); }
                foreach (var l in v["layout"]?["faults"]?.AsArray() ?? []) Console.WriteLine($"  layout {l!["el"]}: {l["what"]} {l["more"]}");
                foreach (var l in v["lists"]?.AsArray() ?? []) Console.WriteLine($"  list {l!["el"]} {l["rows"]} rows, {l["w"]}x{l["h"]}");
                foreach (var e in v["errors"]?.AsArray() ?? []) Console.WriteLine($"  ERROR x{e!["n"]} {e["where"]}: {e["message"]} @ {e["file"]}:{e["line"]} {e["text"]} [{e["during"]}]");
                Console.WriteLine("  logs: " + J(v["logs"], " | ")); Console.WriteLine("  touched: " + J(v["unknown"]));
            }
            Console.WriteLine("mentions, not ok: " + string.Join(", ", r["scan"]!["uses"]!.AsObject().Where(u => u.Value!["status"]!.ToString() != "ok").Select(u => $"{u.Key}={u.Value!["status"]}")) + "; unknown tags: " + r["scan"]!["unknownTags"]!.ToJsonString());
        }
    }
}

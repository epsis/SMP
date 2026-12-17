using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SkinLab;

/// <summary>Something that goes wrong the same way in one or more skins. Fixing it once helps all of them.</summary>
sealed class Cause(string key, string title, string kind)
{
    public string Key => key; public string Title => title; public string Kind => kind;
    public SortedDictionary<string, List<string>> Skins { get; } = new(StringComparer.OrdinalIgnoreCase); // skin -> where in it
    public int Controls; // buttons and sliders that fail because of it
}

sealed class SkinResult
{
    public string Name = "", Folder = ""; public JsonNode Json = null!; public string? Failed;
    public double Score, Controls = 1, Features = 1, Scripts = 1, Layout = 1; public int Works, Tested, Music, Untested, Skin; public bool Special;
    public List<(string View, JsonNode Control, string Verdict, string Why)> Pressed = [];
}

/// <summary>Turns what was measured into scores and causes. All judgement is here; the results themselves stay as measured.</summary>
sealed class Analysis
{
    public string Dir; public List<SkinResult> Skins = []; public Dictionary<string, Cause> Causes = []; public JsonNode? Run; public List<(string Owner, string Name, string Status)> Wmp = [];
    /// <summary>Kinds: gap (a WMP feature), script, control, look, load = ours to look at; service = a music service can't; skin = the skin's own mistake; note = may be meant to.</summary>
    public static readonly string[] Ours = ["gap", "script", "control", "look", "load"];
    public IEnumerable<Cause> Worklist => Causes.Values.Where(c => Ours.Contains(c.Kind)).OrderByDescending(c => c.Skins.Count).ThenByDescending(c => c.Controls).ThenBy(c => c.Title);

    void Add(string key, string title, string kind, string skin, string where, int controls = 0)
    {
        if (!Causes.TryGetValue(key, out var c)) Causes[key] = c = new(key, title, kind);
        if (!c.Skins.TryGetValue(skin, out var l)) c.Skins[skin] = l = [];
        if (l.Count < 40 && !l.Contains(where)) l.Add(where);
        c.Controls += controls;
    }
    static string S(JsonNode? n) => n?.ToString() ?? "";
    static int N(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? (int)d : 0;
    static JsonArray A(JsonNode? n) => n as JsonArray ?? [];

    public Analysis(string dir)
    {
        Dir = Path.GetFullPath(dir); var run = Path.Combine(dir, "run.json"); if (File.Exists(run)) Run = JsonNode.Parse(File.ReadAllText(run));
        foreach (var d in Directory.GetDirectories(Path.Combine(dir, "skins")).Order(StringComparer.OrdinalIgnoreCase)) { var f = Path.Combine(d, "result.json"); if (File.Exists(f)) Skins.Add(One(JsonNode.Parse(File.ReadAllText(f))!, Path.GetFileName(d))); }
        foreach (var x in A(Skins.Select(s => s.Json["sdk"]).FirstOrDefault(x => x != null))) Wmp.Add((S(x![0]), S(x[1]), S(x[2])));
    }

    static string Feature(string f) => f.StartsWith("any.") ? f[4..] + " (any element)" : f.Replace("playlist_object.", "currentPlaylist.");
    /// <summary>Lines "=title|members" of wmp.txt: gaps that are one piece of work.</summary>
    static readonly Dictionary<string, string> Groups = ReadGroups();
    static Dictionary<string, string> ReadGroups()
    {
        using var s = new StreamReader(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("wmp.txt")!);
        return s.ReadToEnd().Split('\n').Where(l => l.StartsWith('=')).Select(l => l.Trim()[1..].Split('|')).SelectMany(p => p[1].Split(' ').Select(m => (m, p[0]))).ToDictionary(x => x.m, x => x.Item2);
    }
    void AddGap(string f, string status, string skin, string where, int controls = 0)
    {
        if (Groups.TryGetValue(f, out var g)) Add("g:" + g, g, "gap", skin, controls > 0 ? where : $"{f[(f.IndexOf('.') + 1)..]} {where}", controls); else Add("f:" + f, Feature(f) + Gap(status), "gap", skin, where, controls);
        Gaps.Add(f);
    }
    public HashSet<string> Gaps = [];
    static string Gap(string status) => status == "none" ? " isn't supported" : status == "stub" ? " is accepted but does nothing" : " always gives the same answer";

    SkinResult One(JsonNode j, string name)
    {
        var r = new SkinResult { Name = name, Folder = name, Json = j, Failed = j["failed"]?.ToString() }; var scan = j["scan"]; r.Special = scan?["special"]?.GetValue<bool>() == true;
        if (r.Failed != null) { Add("load:" + r.Failed, "Skin can't be loaded: " + r.Failed, "load", name, ""); return r; }
        if (r.Special) Add("special", "Has an exception of its own in the engine (TWEAKS)", "look", name, "");
        bool visible = S(j["start"]?["seen"]) is "Yes" or "OffScreen"; if (!visible) Add("load:unseen", "Nothing to see when the skin is opened", "load", name, "");

        // what it mentions, also in parts that were never opened
        double ok = 0, all = 0;
        foreach (var (f, u) in scan?["uses"]?.AsObject() ?? [])
        {
            var st = S(u!["status"]); if (st == "skin") continue;
            if (st == "spotify") { Add("f:" + f, Feature(f), "service", name, S(u["where"])); continue; }
            all++; if (st == "ok") { ok++; continue; }
            if (st == "part") ok += 0.5;
            AddGap(f, st, name, S(u["where"]));
        }
        foreach (var (t, n) in scan?["unknownTags"]?.AsObject() ?? []) { all++; Add("tag:" + t, $"<{t}> element isn't supported", "gap", name, n + "×"); }
        r.Features = all > 0 ? ok / all : 1;

        double run = 0, broke = 0, shown = 0, faults = 0;
        foreach (var v in A(j["views"]))
        {
            var id = S(v!["id"]); var seen = new HashSet<string>(); var logs = A(v["logs"]).Select(S).ToList();
            if (v["failed"] is { } vf) { Add("view:" + Regex.Replace(S(vf), "pressed: .*", "pressed"), "Window: " + Regex.Replace(S(vf), "pressed: .*", "pressed"), "load", name, id + " " + S(vf)); broke += 5; run += 5; }
            run += N(v["handlersRun"]);
            foreach (var e in A(v["errors"]))
            {
                var (key, title, kind) = Blame(S(e!["message"]), scan, S(e["where"]));
                var at = $"{id}: {S(e["where"])}{(S(e["file"]) != "" ? $" — {S(e["file"])}{(N(e["line"]) > 0 ? ":" + S(e["line"]) : "")}" : "")} {S(e["text"])}";
                Add(key, title, kind, name, at + " — " + S(e["message"])); if (kind != "skin" && seen.Add(S(e["where"]))) { broke++; run++; }
            }
            foreach (var l in logs)
                if (l.StartsWith("missing image ")) Add("skin:missing", "A picture the skin names isn't in its file", "skin", name, l[14..]);
                else if (l.StartsWith("image ")) Add("pic", "A picture can't be read", "look", name, l[6..]);
                else if (l.Contains(": no pixels for ")) Add("skin:map", "A button has no area in its map picture", "skin", name, l);
                else if (l.StartsWith("missing script ")) Add("skin:script", "A script the skin names isn't in its file", "skin", name, l[15..]);
            shown += N(v["layout"]?["checked"]);
            foreach (var f in A(v["layout"]?["faults"]).DistinctBy(x => S(x!["el"]) + S(x["what"]) + S(x["box"])))
            {
                var what = S(f!["what"]); if (what == "no size" && logs.Contains("missing image " + S(f["more"]).ToLowerInvariant())) continue; // no picture, no size: the skin's own doing
                bool parked = what.EndsWith("outside the window") || what == "visualiser over the frame"; if (!parked) faults++; // things often wait outside until they slide in
                var title = what switch { "text cut off" => "Text doesn't fit its place", "no size" => "Has a picture but no size, so it isn't shown", "picture all see-through" => "A picture becomes see-through as a whole", "visualiser over the frame" => "The visualiser may cover the frame (look at the picture)", "outside the window" => "Sits outside the window (may be meant to)", _ => char.ToUpper(what[0]) + what[1..] };
                Add("look:" + what, title, parked ? "note" : "look", name, $"{id}: {S(f["el"])} {S(f["more"])}");
            }
            foreach (var c in A(v["controls"])) Judge(r, scan, id, c!, logs);
            foreach (var l in A(v["lists"])) if (S(l!["tag"]) != "listbox" && N(l["rows"]) == 0 && N(l["h"]) > 20) Add("list:empty", "The playlist stays empty", "control", name, $"{id}: {S(l["el"])}");
        }
        r.Controls = r.Tested > 0 ? (double)r.Works / r.Tested : 1; r.Scripts = run > 0 ? Math.Max(0, 1 - broke / run) : 1; r.Layout = shown > 0 ? Math.Max(0, 1 - 2 * faults / shown) : 1;
        r.Score = visible ? Math.Round(100 * (0.45 * r.Controls + 0.2 * r.Features + 0.2 * r.Scripts + 0.15 * r.Layout), 1) : 0;
        return r;
    }

    void Judge(SkinResult r, JsonNode? scan, string id, JsonNode c, List<string> logs)
    {
        var label = $"{id}: {S(c["el"])}{(S(c["label"]) != "" ? $" “{S(c["label"])}”" : "")}"; string verdict = "bad", why = "", o = S(c["out"]); var did = string.Join(", ", A(c["did"])); var stubs = A(c["stubs"]).Select(x => S(x).Split(':')).ToList(); var code = S(c["code"]);
        switch (o)
        {
            case "works": verdict = "good"; why = did; break;
            case "spotify": verdict = "service"; why = string.Join(", ", stubs.Select(x => x[^1])); break;
            case "hidden": case "disabled": case "untried": verdict = "untested"; why = o == "hidden" ? "never came into view" : o == "disabled" ? "switched off all the time" : "no time left"; break;
            case "error":
                var (key, title, kind) = Blame(S(c["error"]), scan, S(c["where"])); why = S(c["error"]) + (S(c["text"]) != "" ? " — " + S(c["text"]) : "");
                if (kind != "skin") Add(key, title, kind, r.Name, label, 1);
                else if (did != "") { verdict = "good"; why = did + " (then the skin's own mistake: " + why + ")"; }
                else verdict = "skin";
                break;
            case "stub":
                foreach (var f in stubs.Where(x => x[0] != "spotify").Take(3)) AddGap(f[1], f[0], r.Name, label, 1);
                why = "only asks for what isn't supported: " + string.Join(", ", stubs.Select(x => x[^1])); break;
            case "unreachable":
                why = S(c["why"]) + (S(c["by"]) != "" ? " by " + S(c["by"]) : "");
                if (S(c["why"]).StartsWith("has no area") || S(c["why"]) == "has no size" && logs.Any(l => l.StartsWith("missing image"))) { verdict = "skin"; break; }
                Add("reach:" + S(c["why"]), S(c["why"]) switch { "is cut away by the box around it" => "A panel's background picture cuts away the buttons and sliders inside it", "is see-through everywhere" => "Buttons with an invisible picture can't be pressed", "is covered" => "A button or slider can't be pressed: something lies over it", var x => $"A button or slider can't be pressed: it {x}" }, "control", r.Name, $"{label} {S(c["by"])}", 1); break;
            case "self": why = "only its own look changes"; Add("dead:self", "Pressing only changes the button's own look", "control", r.Name, label + " — " + code, 1); break;
            default: why = "nothing happens"; Add("dead", "Pressing does nothing, without an error", "control", r.Name, label + " — " + code, 1); break;
        }
        r.Pressed.Add((id, c, verdict, why));
        if (verdict == "good") { r.Works++; r.Tested++; } else if (verdict == "bad") r.Tested++; else if (verdict == "service") r.Music++; else if (verdict == "skin") r.Skin++; else r.Untested++;
    }

    /// <summary>Every name in wmp.txt, whichever element it belongs to.</summary>
    static readonly HashSet<string> Offered = ReadOffered();
    static HashSet<string> ReadOffered()
    {
        using var s = new StreamReader(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("wmp.txt")!);
        return s.ReadToEnd().Split('\n').Where(l => l.Length > 0 && l[0] is not ('#' or '=' or '!')).SelectMany(l => Regex.Matches(l.ToLowerInvariant(), @"[a-z_]\w+").Select(m => m.Value)).ToHashSet();
    }

    /// <summary>Whose doing a script error is: a name that exists nowhere in the skin would fail in WMP too.</summary>
    static (string Key, string Title, string Kind) Blame(string msg, JsonNode? scan, string where)
    {
        var m = Regex.Match(msg, @"^(\S+) is not defined$");
        if (m.Success)
        {
            var n = m.Groups[1].Value; var defined = A(scan?["defined"]).Select(S).ToList();
            if (scan?["ids"]?[n.ToLowerInvariant()] != null) return ("err:other", "A script uses an element of another window of the skin", "script");
            if (defined.Contains(n)) return ("skin:order", "A script uses a name from a script that this window doesn't load", "skin");
            if (defined.Contains(n, StringComparer.OrdinalIgnoreCase)) return ("skin:case", "A script writes one of its own names with other capitals", "skin");
            return ("skin:name", "A script uses a name that is nowhere in the skin", "skin");
        }
        m = Regex.Match(msg, @"([\w$]+) is not a function$"); if (m.Success && !Offered.Contains(m.Groups[1].Value.ToLowerInvariant())) return ("skin:call", "A script calls something that WMP doesn't have", "skin"); if (m.Success) return ("err:call:" + m.Groups[1].Value.ToLowerInvariant(), $"Script: {m.Groups[1].Value}() isn't there for that element", "script");
        m = Regex.Match(msg, @"(?:reading|setting) '([^']+)'"); if (m.Success) return ("err:read:" + m.Groups[1].Value.ToLowerInvariant(), $"Script: something is missing where .{m.Groups[1].Value} is wanted", "script");
        if (msg.StartsWith("Invalid left-hand side")) return ("err:assigncall", "Old JScript: setting the result of a call, as in eq.gainLevels(3) = 5", "script");
        if (Regex.IsMatch(msg, "^window \".*\" is not in the skin")) return ("skin:window", "Opens a window that the skin doesn't have", "skin");
        if (where.StartsWith("script ") || Regex.IsMatch(msg, "Unexpected|Invalid or|[Mm]issing \\)")) return ("err:syntax:" + msg, "Script can't be read: " + msg, "script");
        return ("err:" + msg, "Script: " + msg, "script");
    }
}

using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SkinLab;

/// <summary>Two runs side by side: scores, causes that came or went, buttons that changed, and windows that look different.</summary>
static class Compare
{
    static string E(object? s) => Html.E(s);
    static string Key((string View, JsonNode Control, string Verdict, string Why) p) => p.View + "|" + p.Control["el"] + "|" + p.Control["code"];

    public static string Write(string before, string after)
    {
        var a = new Analysis(before); var z = new Analysis(after); var b = new StringBuilder(); var old = a.Skins.ToDictionary(s => s.Name);
        var pairs = z.Skins.Where(s => old.ContainsKey(s.Name)).Select(s => (Old: old[s.Name], New: s)).ToList();
        var moved = pairs.Where(p => Math.Abs(p.New.Score - p.Old.Score) >= 0.5).OrderBy(p => p.New.Score - p.Old.Score).ToList();
        var buttons = pairs.SelectMany(p =>
        {
            var was = p.Old.Pressed.GroupBy(Key).ToDictionary(g => g.Key, g => g.First());
            return p.New.Pressed.GroupBy(Key).Select(g => g.First()).Where(n => was.TryGetValue(Key(n), out var o) && o.Verdict != n.Verdict).Select(n => (Skin: p.New, New: n, Old: was[Key(n)]));
        }).ToList();
        var worse = buttons.Where(x => x.Old.Verdict == "good" && x.New.Verdict == "bad").ToList(); var better = buttons.Where(x => x.Old.Verdict == "bad" && x.New.Verdict == "good").ToList();
        var looks = new List<(string Skin, string View, double Part, string Png)>();
        Parallel.ForEach(pairs, p =>
        {
            foreach (var v in p.New.Json["views"]?.AsArray() ?? [])
            {
                var o = p.Old.Json["views"]?.AsArray().FirstOrDefault(x => x!["id"]?.ToString() == v!["id"]?.ToString()); if (o?["before"] == null || v!["before"]?.ToString() is not { } png) continue;
                if (Differs(Path.Combine(a.Dir, "skins", p.Old.Folder, png), Path.Combine(z.Dir, "skins", p.New.Folder, png), v) is > 0.01 and var d) lock (looks) looks.Add((p.New.Name, v["id"]?.ToString() ?? "", d, png));
            }
        });

        void Fact(object n, string what, string tone = "") => b.Append($"<div><b class=\"{tone}\">{n}</b><span>{what}</span></div>");
        b.Append($"<p><a href=\"report.html\">Report of the later run</a></p><h1>What changed</h1><p class=\"dim\">From {E(Path.GetFileName(a.Dir))} to {E(Path.GetFileName(z.Dir))}, {pairs.Count} skins in both.</p><div class=\"facts\">");
        int up = moved.Count(p => p.New.Score > p.Old.Score), down = moved.Count - up; Fact(up, "skins better", "good"); Fact(down, "skins worse", "bad"); Fact(better.Count, "buttons that work now", "good"); Fact(worse.Count, "buttons that stopped working", "bad"); Fact(looks.Count, "windows that look different"); b.Append("</div>");
        void Table(string title, IEnumerable<string> rows) { var l = rows.ToList(); if (l.Count > 0) b.Append($"<h2>{title}</h2><table><tbody>{string.Concat(l)}</tbody></table>"); }
        Table("Buttons that stopped working", worse.Select(x => $"<tr><td><a href=\"{Html.Link(x.Skin.Folder)}\">{E(x.Skin.Name)}</a></td><td>{E(x.New.View)}: {E(x.New.Control["el"])} {E(x.New.Control["label"])}</td><td class=\"bad\">{E(x.New.Why)}</td></tr>"));
        Table("Scores", moved.Select(p => $"<tr><td><a href=\"{Html.Link(p.New.Folder)}\">{E(p.New.Name)}</a></td><td class=\"n\">{p.Old.Score:0} → {p.New.Score:0}</td><td class=\"n {(p.New.Score > p.Old.Score ? "good" : "bad")}\">{p.New.Score - p.Old.Score:+0.0;−0.0}</td></tr>"));
        var causes = a.Causes.Keys.Union(z.Causes.Keys).Select(k => (Cause: z.Causes.GetValueOrDefault(k) ?? a.Causes[k], Was: a.Causes.GetValueOrDefault(k)?.Skins.Count ?? 0, Now: z.Causes.GetValueOrDefault(k)?.Skins.Count ?? 0)).Where(x => Analysis.Ours.Contains(x.Cause.Kind) && x.Was != x.Now).OrderByDescending(x => x.Now - x.Was);
        Table("Root causes: skins affected", causes.Select(x => $"<tr><td>{E(x.Cause.Title)}</td><td class=\"n {(x.Now < x.Was ? "good" : "bad")}\">{x.Was} → {x.Now}</td></tr>"));
        string Src(string run, string skin, string png) => new Uri(Path.Combine(run, "skins", skin, png)).AbsoluteUri;
        Table("Windows that look different", looks.OrderByDescending(x => x.Part).Select(x => $"<tr><td>{E(x.Skin)}: {E(x.View)}<br><span class=\"dim\">{x.Part * 100:0}% of it</span></td><td><div class=\"shots\"><div class=\"shot\"><img src=\"{Src(a.Dir, x.Skin, x.Png)}\" alt=\"before\"></div><div class=\"shot\"><img src=\"{Src(z.Dir, x.Skin, x.Png)}\" alt=\"after\"></div></div></td></tr>"));
        Table("Buttons that work now", better.Select(x => $"<tr><td><a href=\"{Html.Link(x.Skin.Folder)}\">{E(x.Skin.Name)}</a></td><td>{E(x.New.View)}: {E(x.New.Control["el"])} {E(x.New.Control["label"])}</td><td class=\"dim\">was: {E(x.Old.Why)}</td></tr>"));
        var file = Path.Combine(z.Dir, "compare.html"); File.WriteAllText(file, Html.Page("SkinLab: what changed", b.ToString()));
        return $"skins: {up} better, {down} worse; buttons: {better.Count} work now, {worse.Count} stopped working; {looks.Count} windows look different\n{file}";
    }

    static (byte[] P, int W, int H) Read(string f)
    {
        using var s = File.OpenRead(f); var p = new FormatConvertedBitmap(BitmapFrame.Create(s, BitmapCreateOptions.None, BitmapCacheOption.OnLoad), PixelFormats.Bgra32, null, 0);
        var b = new byte[p.PixelWidth * p.PixelHeight * 4]; p.CopyPixels(b, p.PixelWidth * 4, 0); return (b, p.PixelWidth, p.PixelHeight);
    }

    /// <summary>Part of the picture that differs, leaving out what moves by itself (visualisers, times, sliders).</summary>
    static double? Differs(string f, string g, JsonNode view)
    {
        if (!File.Exists(f) || !File.Exists(g)) return null;
        var x = Read(f); var y = Read(g); if (x.W != y.W || x.H != y.H) return 1;
        double k = x.W / Math.Max(1, view["w"]?.GetValue<double>() ?? x.W); var skip = (view["moving"]?.AsArray() ?? []).Select(r => r!.AsArray().Select(n => n!.GetValue<double>() * k).ToArray()).ToList(); long n = 0, d = 0;
        for (int j = 0; j < x.H; j += 2)
            for (int i = 0; i < x.W; i += 2)
            {
                if (skip.Any(r => i >= r[0] - 1 && j >= r[1] - 1 && i <= r[0] + r[2] + 1 && j <= r[1] + r[3] + 1)) continue;
                int o = (j * x.W + i) * 4; if (x.P[o + 3] < 8 && y.P[o + 3] < 8) continue; n++;
                if (Math.Abs(x.P[o] - y.P[o]) + Math.Abs(x.P[o + 1] - y.P[o + 1]) + Math.Abs(x.P[o + 2] - y.P[o + 2]) + Math.Abs(x.P[o + 3] - y.P[o + 3]) > 60) d++;
            }
        return n == 0 ? 0 : (double)d / n;
    }
}

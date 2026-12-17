using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkinLab;

static class Html
{
    public static string E(object? s) => WebUtility.HtmlEncode(s?.ToString() ?? "");
    public static string Page(string title, string body)
    {
        using var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("report.css")!);
        return $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>{E(title)}</title><style>{s.ReadToEnd()}</style></head><body><main>{body}</main></body></html>";
    }
    public static string Tone(double pct) => pct >= 90 ? "good" : pct >= 70 ? "warn" : "bad";
    public static string Bar(double pct) => $"<span class=\"bar\"><i style=\"width:{pct:0}%;background:var(--{Tone(pct)})\"></i></span>";
    public static string Link(string folder) => "skins/" + Uri.EscapeDataString(folder) + "/index.html";
    public const string Script = """
        <script>
        document.querySelectorAll('th.sort').forEach(h => h.onclick = () => {
          const b = h.closest('table').tBodies[0], n = [...h.parentNode.children].indexOf(h), d = h.dataset.d = h.dataset.d === '1' ? '-1' : '1', v = r => r.cells[n].dataset.v ?? r.cells[n].textContent;
          [...b.rows].sort((x, y) => (isNaN(v(x)) || isNaN(v(y)) ? v(x).localeCompare(v(y)) : v(x) - v(y)) * d).forEach(r => b.append(r)); });
        const q = document.getElementById('find');
        if (q) q.oninput = () => { for (const r of document.querySelectorAll('#skins tbody tr')) r.style.display = r.textContent.toLowerCase().includes(q.value.toLowerCase()) ? '' : 'none'; };
        </script>
        """;
}

static class Report
{
    static string E(object? s) => Html.E(s);

    public static void Write(string dir, string? before)
    {
        var a = new Analysis(dir); var was = before != null ? new Analysis(before).Skins.ToDictionary(s => s.Name, s => s.Score) : [];
        var b = new StringBuilder(); var ours = a.Worklist.ToList(); var ok = a.Skins.Where(s => s.Failed == null).ToList(); var scores = a.Skins.Select(s => s.Score).Order().ToList(); int secs = a.Run?["seconds"]?.GetValue<int>() ?? 0;
        b.Append($"<h1>How much of each skin works</h1><p class=\"dim\">{a.Skins.Count} skins, tested {E(a.Run?["at"]?.ToString().Replace('T', ' ').Split('.')[0])} in {secs / 60} min {secs % 60} s. Every window of each skin was opened off screen with a pretend player, and every button and slider that could be reached was pressed.{(before != null ? " <a href=\"compare.html\">What changed since the run before</a>" : "")}</p>");
        void Fact(object n, string what) => b.Append($"<div><b>{n}</b><span>{what}</span></div>");
        b.Append("<div class=\"facts\">"); Fact($"{(scores.Count == 0 ? 0 : scores[scores.Count / 2]):0}", "middle score of 100"); Fact($"{ok.Sum(s => s.Works)} of {ok.Sum(s => s.Tested)}", "buttons and sliders that work"); Fact(ok.Sum(s => s.Music), "only for what Spotify can’t do"); Fact(ok.Sum(s => s.Untested), "couldn’t be tested"); Fact(ours.Count, "causes to look at"); b.Append("</div>");
        var bins = Enumerable.Range(0, 10).Select(i => a.Skins.Count(s => Math.Min(9, (int)(s.Score / 10)) == i)).ToList();
        b.Append("<div class=\"hist\" role=\"img\" aria-label=\"How many skins have which score\">"); for (int i = 0; i < 10; i++) b.Append($"<div>{(bins[i] > 0 ? bins[i] : "")}<i style=\"height:{75.0 * bins[i] / Math.Max(1, bins.Max()):0.#}%\"></i>{i * 10}–{(i == 9 ? 100 : i * 10 + 9)}</div>");
        b.Append("</div><p class=\"dim\">Number of skins by score. The score counts buttons and sliders that work (45%), WMP features the skin uses that the engine has (20%), scripts that run without an error of ours (20%), and parts without a visible fault (15%). What no music service offers, such as the equaliser, and mistakes in the skin itself don’t count. It can’t tell whether a skin looks exactly as it did in Windows Media Player.</p>");

        b.Append("<h2>Root causes, most skins first</h2><p class=\"dim\">Each line is one thing in the engine. Fixing it helps every skin listed, and skins never tested that do the same. Open a line to see where.</p><table><thead><tr><th class=\"n\">Skins</th><th class=\"n\">Buttons</th><th>What</th><th>Kind</th></tr></thead><tbody>"); Rows(ours); b.Append("</tbody></table>");

        b.Append("<h2>Skins</h2><p><input id=\"find\" placeholder=\"Find a skin\" aria-label=\"Find a skin\"></p><table id=\"skins\"><thead><tr><th class=\"sort\">Skin</th><th class=\"sort\">Score</th><th class=\"sort n\">Buttons that work</th><th class=\"sort n\">Features</th><th class=\"sort n\">Scripts</th><th class=\"sort n\">Looks</th><th class=\"sort n\">Untested</th></tr></thead><tbody>");
        foreach (var s in a.Skins.OrderBy(s => s.Score).ThenBy(s => s.Name))
        {
            string P(double x) => $"<td class=\"n\" data-v=\"{x:0.000}\">{x * 100:0}%</td>";
            var d = was.TryGetValue(s.Name, out var w) && Math.Abs(s.Score - w) >= 0.5 ? $" <span class=\"{(s.Score > w ? "good" : "bad")}\">{s.Score - w:+0.0;−0.0}</span>" : "";
            b.Append($"<tr><td><a href=\"{Html.Link(s.Folder)}\">{E(s.Name)}</a>{(s.Failed != null ? $" <span class=\"bad\">{E(s.Failed)}</span>" : "")}</td><td data-v=\"{s.Score}\">{Html.Bar(s.Score)}{s.Score:0}{d}</td><td class=\"n\" data-v=\"{s.Controls:0.000}\">{s.Works} of {s.Tested}</td>{P(s.Features)}{P(s.Scripts)}{P(s.Layout)}<td class=\"n\">{s.Untested}</td></tr>");
            Skin(a, s);
        }
        b.Append("</tbody></table>");

        b.Append("<h2>WMP features the engine lacks that none of these skins use</h2><p class=\"dim\">A skin never tested may. Elements, player, controls and settings come from Microsoft’s skin reference; the rest from general knowledge.</p>");
        var used = a.Gaps;
        foreach (var g in a.Wmp.Where(x => x.Status is "none" or "stub" && !used.Contains(x.Owner + "." + x.Name)).Distinct().GroupBy(x => x.Owner)) b.Append($"<p><b>{E(g.Key == "any" ? "any element" : g.Key)}</b> <code>{E(string.Join(" ", g.Select(x => x.Name)))}</code></p>");
        b.Append("<h2>Probably not the engine’s doing</h2><p class=\"dim\">Mistakes in the skins themselves, and parts parked outside the window, usually until they slide in.</p><table><tbody>"); Rows(a.Causes.Values.Where(c => c.Kind is "skin" or "note").OrderByDescending(c => c.Skins.Count)); b.Append("</tbody></table>");
        b.Append("<h2>What a music service can’t do</h2><p class=\"dim\">Used by skins, but Spotify offers no way: video, discs and the like.</p><table><tbody>"); Rows(a.Causes.Values.Where(c => c.Kind == "service").OrderByDescending(c => c.Skins.Count)); b.Append("</tbody></table>");
        File.WriteAllText(Path.Combine(dir, "report.html"), Html.Page("SkinLab", b + Html.Script));
        File.WriteAllText(Path.Combine(dir, "summary.json"), JsonSerializer.Serialize(new
        {
            skins = a.Skins.Select(s => new { name = s.Name, score = s.Score, controls = s.Controls, features = s.Features, scripts = s.Scripts, looks = s.Layout, works = s.Works, tested = s.Tested, service = s.Music, untested = s.Untested, failed = s.Failed }),
            causes = a.Causes.Values.OrderByDescending(c => c.Skins.Count).Select(c => new { key = c.Key, title = c.Title, kind = c.Kind, skins = c.Skins.Count, buttons = c.Controls, where = c.Skins }),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        void Rows(IEnumerable<Cause> list)
        {
            foreach (var c in list)
            {
                var where = string.Concat(c.Skins.Select(s => $"<li><a href=\"{Html.Link(s.Key)}\">{E(s.Key)}</a> <code>{E(string.Join(" · ", s.Value.Take(4)))}{(s.Value.Count > 4 ? $" · {s.Value.Count - 4} more" : "")}</code></li>"));
                var kind = c.Kind switch { "gap" => "missing feature", "script" => "script error", "control" => "button or slider", "look" => "looks", "load" => "loading", _ => "" };
                b.Append($"<tr><td class=\"n\">{c.Skins.Count}</td><td class=\"n\">{(c.Controls > 0 ? c.Controls : "")}</td><td><details><summary>{E(c.Title)}</summary><ul>{where}</ul></details></td><td class=\"dim\">{kind}</td></tr>");
            }
        }
    }

    static void Skin(Analysis a, SkinResult s)
    {
        var b = new StringBuilder(); var folder = Path.Combine(a.Dir, "skins", s.Folder);
        b.Append($"<p><a href=\"../../report.html\">All skins</a></p><h1>{E(s.Name)}</h1><p class=\"dim\">{E(s.Json["file"])}</p>");
        b.Append($"<div class=\"facts\"><div><b class=\"{Html.Tone(s.Score)}\">{s.Score:0}</b><span>score</span></div><div><b>{s.Works} of {s.Tested}</b><span>buttons that work</span></div><div><b>{s.Features * 100:0}%</b><span>features</span></div><div><b>{s.Scripts * 100:0}%</b><span>scripts</span></div><div><b>{s.Layout * 100:0}%</b><span>looks</span></div></div>");
        foreach (var n in s.Json["notes"]?.AsArray() ?? []) b.Append($"<p class=\"warn\">{E(n)}</p>");
        b.Append("<h2>What stands in its way</h2><table><tbody>");
        foreach (var c in a.Causes.Values.Where(c => c.Kind is not ("note" or "service") && c.Skins.ContainsKey(s.Name)).OrderBy(c => c.Kind == "skin").ThenByDescending(c => c.Controls))
            b.Append($"<tr><td>{E(c.Title)}{(c.Kind == "skin" ? " <span class=\"dim\">(the skin’s own mistake)</span>" : "")}<br><code>{string.Join("<br>", c.Skins[s.Name].Take(12).Select(E))}</code></td></tr>");
        b.Append("</tbody></table>");
        foreach (var v in s.Json["views"]?.AsArray() ?? [])
        {
            var id = v!["id"]?.ToString() ?? ""; var mine = s.Pressed.Where(p => p.View == id).ToList(); double w = v["w"]?.GetValue<double>() ?? 0, h = v["h"]?.GetValue<double>() ?? 0; bool bad = mine.Any(p => p.Verdict == "bad");
            b.Append($"<h2>Window {E(id == "" ? "(no name)" : id)}</h2><p class=\"dim\">{(v["handedOver"]?.GetValue<bool>() == true ? "Opens another window and closes itself." : w < 2 ? "Works behind the scenes; nothing to see." : $"{w:0} × {h:0}, ready in {v["readyMs"]} ms")}{(v["failed"] is { } f ? $" <span class=\"bad\">{E(f)}</span>" : "")}</p><div class=\"shots\">");
            foreach (var (k, cap) in new[] { ("before", "As it opens"), ("after", "After everything was pressed") })
            {
                if (v[k]?.ToString() is not { } png || !File.Exists(Path.Combine(folder, png)) || w <= 1) continue;
                b.Append($"<figure><div class=\"shot\"><img src=\"{Uri.EscapeDataString(png)}\" alt=\"{E(cap)}\">");
                if (k == "before") foreach (var p in mine.Where(p => p.Verdict == "bad"))
                    if (p.Control["box"] is JsonArray x) { double X(int i) => x[i]!.GetValue<double>(); if (X(0) < w && X(1) < h) b.Append($"<i title=\"{E(p.Control["el"])}: {E(p.Why)}\" style=\"left:{100 * X(0) / w:0.#}%;top:{100 * X(1) / h:0.#}%;width:{100 * X(2) / w:0.#}%;height:{100 * X(3) / h:0.#}%\"></i>"); }
                b.Append($"</div><figcaption>{cap}{(k == "before" && bad ? "; red: doesn’t work" : "")}</figcaption></figure>");
            }
            b.Append("</div>"); if (mine.Count == 0) continue;
            b.Append("<table><thead><tr><th>Button or slider</th><th>Result</th><th>What happened</th></tr></thead><tbody>");
            foreach (var p in mine.OrderBy(p => p.Verdict switch { "bad" => 0, "skin" => 1, "untested" => 2, "service" => 3, _ => 4 }))
            {
                var label = p.Control["label"]?.ToString() is { Length: > 0 } l ? l : p.Control["el"]?.ToString(); var said = p.Verdict switch { "good" => "works", "bad" => "doesn’t work", "service" => "Spotify can’t", "skin" => "skin’s mistake", _ => "untested" };
                b.Append($"<tr><td>{E(label)}<br><code>{E(p.Control["el"])}</code></td><td class=\"{p.Verdict}\">{said}</td><td>{E(p.Why)}{(p.Verdict == "good" ? "" : $"<br><code>{E(p.Control["code"])}</code>")}</td></tr>");
            }
            b.Append("</tbody></table>");
        }
        File.WriteAllText(Path.Combine(folder, "index.html"), Html.Page(s.Name, b.ToString()));
    }
}

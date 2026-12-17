using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using SkinPlayer;
using SkinPlayer.Skins;
using SkinPlayer.Spotify;

namespace SkinLab;

/// <summary>One skin: opened as a user would, then every window of it on its own, pressing everything there is.</summary>
static class One
{
    static bool _block;

    public static int Run(string skin, string dir, string? engine)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown }; int code = 0; var r = new JsonObject { ["name"] = Path.GetFileName(dir), ["file"] = skin };
        app.DispatcherUnhandledException += (_, e) => { Note("app: " + e.Exception.Message); e.Handled = true; };
        void Note(string s) => (r["notes"] ??= new JsonArray()).AsArray().Add(s);
        SkinWindow.EngineFile = Instrument(engine);
        app.Startup += async (_, _) =>
        {
            try { await TestAsync(skin, dir, r, Note); }
            catch (Exception ex) { r["failed"] = ex.Message; Note(ex.ToString()); }
            File.WriteAllText(Path.Combine(dir, "result.json"), r.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            app.Shutdown();
        };
        app.Run(); Environment.Exit(code); return code;
    }

    /// <summary>The player's engine with the probe worked in. The places it hooks into must be there exactly once, or the tool says so.</summary>
    static Func<string, byte[]?> Instrument(string? engineFile)
    {
        string Own(string n) { using var s = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(n)!); return s.ReadToEnd(); }
        string js; if (engineFile != null) js = File.ReadAllText(engineFile); else using (var s = new StreamReader(typeof(SkinWindow).Assembly.GetManifestResourceStream("Engine.engine.js")!)) js = s.ReadToEnd();
        js = js.Replace("\r\n", "\n"); var plain = js;
        void Put(string at, string with) { int i = js.IndexOf(at, StringComparison.Ordinal); if (i < 0 || js.IndexOf(at, i + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException("SkinLab no longer fits the engine: look for " + at); js = js.Replace(at, with); }
        // what the engine's code does with an attribute: named outside the tables that only list names
        var code = string.Join("\n", plain.Split('\n').Where(l => !Regex.IsMatch(l, @"^const (NUM|BOOL|DEFAULTS|GEO|PRESET|HAS_CANVAS)\b|^  \w+(slider|button|text|element): \{")));
        var words = Regex.Matches(code, @"(?:\.|')([a-z_]\w+)\b", RegexOptions.None).Select(m => m.Groups[1].Value).Where(w => w == w.ToLowerInvariant()).Distinct();
        Put("const host = m => window.chrome.webview.postMessage(m);\n", Own("probe-head.js").Replace("__WORDS__", JsonSerializer.Serialize(words)) + "const host = m => LAB.host(m);\n");
        Put("logged.size < 400", "logged.size < 5000");
        Put("function com(label, members) {\n", "function com(label, members) {\n  LAB.coms[label] ??= members;\n");
        Put("const l = lc(k), d = map.get(l);\n", "const l = lc(k), d = map.get(l); LAB.touch('~' + label, l);\n");
        Put("const d = map.get(lc(k));\n", "const d = map.get(lc(k)); LAB.touch('~' + label, lc(k));\n");
        Put("typeof k === 'symbol' ? undefined : t.get(lc(k), k),", "typeof k === 'symbol' ? undefined : (LAB.touch(t.tag, lc(k)), t.get(lc(k), k)),");
        Put("set: (t, k, v) => { t.set(lc(k), v); return true; }", "set: (t, k, v) => { LAB.touch(t.tag, lc(k)); t.set(lc(k), v); return true; }");
        Put("} catch (e) { logOnce(`${this.tag}${this.id ? '#' + this.id : ''} ${name}: ${e.message}`); }", "  LAB.ran(this, name);\n    } catch (e) { LAB.err(e, this, name); }");
        Put("good.push(src); }", "good.push(src); LAB.code.push([name, src]); }");
        Put("catch (e) { log(`script ${name}: ${e.message}`); }", "catch (e) { LAB.err(e, null, 'script ' + name + ' can\\'t be read'); }");
        Put("catch (e) { log('script: ' + e.message); }", "catch (e) { LAB.err(e, null, 'script while loading'); }");
        Put("catch (e) { logOnce(`${b.el.tag} ${b.k}: ${e.message}`); continue; }", "catch (e) { LAB.err(e, b.el, b.k); continue; }");
        Put("catch (e) { if (report) logOnce(`${b.el.tag} ${b.k}: ${e.message}`); }", "catch (e) { if (report) LAB.err(e, b.el, b.k); }");
        Put("catch (e) { logOnce(`${el.tag} ${k}=\"${code.slice(0, 80)}\": ${e.message}`); }", "catch (e) { LAB.err(e, el, k); }");
        int end = js.LastIndexOf("host({ t: 'ready' });", StringComparison.Ordinal); if (end < 0) throw new InvalidOperationException("SkinLab no longer fits the engine: no ready");
        js = js.Insert(end, Own("probe.js").Replace("__WMP__", Reference(Own("wmp.txt"))));
        return name => name == "engine.js" ? Encoding.UTF8.GetBytes(js.Replace("__BLOCK__", _block ? "true" : "false")) : null;
    }

    static string Reference(string text)
    {
        var o = new JsonObject();
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l != "" && l[0] is not ('#' or '=')))
        {
            var p = line.Split('|'); JsonArray List(string s) => [.. s.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => (JsonNode)x)];
            if (p[0][0] == '!') { o[p[0]] = List(p[1]); continue; }
            var e = new JsonObject(); foreach (var part in p.Skip(1).Where(x => x.Length > 2 && x[1] == ':')) e[part[..1]] = List(part[2..]); o[p[0]] = e;
        }
        return o.ToJsonString();
    }

    static async Task<JsonNode?> Js(SkinWindow w, string code)
    {
        var t = w.Core.ExecuteScriptAsync(code); if (await Task.WhenAny(t, Task.Delay(10000)) != t) throw new TimeoutException("the skin's window stopped answering"); return JsonNode.Parse(await t);
    }
    static async Task<bool> Until(Func<bool> f, int ms) { for (int i = 0; i < ms / 50 && !f(); i++) await Task.Delay(50); return f(); }
    static string Safe(string s) => s == "" ? "view" : string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
    /// <summary>What can be seen of a skin. A skin may be swapping its first window for another one, so "nothing" is looked at again.</summary>
    static async Task<string?> Seen(SkinSession s) { string? seen = null; for (int i = 0; i < 5; i++) { seen = (await s.LookAsync())?.ToString(); if (seen is not (null or "Nothing")) break; await Task.Delay(1000); } return seen; }
    static async Task<string?> Shoot(SkinWindow w, string dir, string name)
    {
        using var ms = new MemoryStream(); var shot = w.Core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        if (await Task.WhenAny(shot, Task.Delay(6000)) != shot) return null; await shot; File.WriteAllBytes(Path.Combine(dir, name + ".png"), ms.ToArray()); return name + ".png";
    }

    static async Task TestAsync(string file, string dir, JsonObject r, Action<string> note)
    {
        Log.Written += l => { if (l.Contains("couldn't read")) note(l); };
        Settings.Current.LikeHotkey = false;
        var package = new SkinPackage(file); string[] views;

        // 1. as a user opens it
        _block = false;
        {
            var s = new SkinSession(package, new DemoPlayer()) { IsTest = true }; bool ended = false; s.Ended += _ => ended = true; s.Start();
            await Until(() => ended || s.Windows.Any(w => w.EngineReady && w.IsPlaced), 15000); await Task.Delay(1800);
            views = s.Views; var start = new JsonObject { ["closedItself"] = ended, ["seen"] = ended ? "Nothing" : await Seen(s) };
            var open = new JsonArray(); foreach (var w in s.Windows.Where(w => w.IsPlaced).ToList()) open.Add(new JsonObject { ["view"] = w.ViewId, ["w"] = w.Width, ["h"] = w.Height, ["shot"] = await Shoot(w, dir, "start-" + Safe(w.ViewId)) });
            start["windows"] = open; r["start"] = start;
            if (s.Windows.FirstOrDefault(w => w.Core != null) is { } any) { r["scan"] = await Js(any, "window.__lab.scan()"); r["sdk"] = await Js(any, "window.__lab.sdk()"); }
            s.End(false); await Task.Delay(300);
        }

        // 2. every window on its own; what it opens or closes is noted, not done
        _block = true; var list = new JsonArray(); r["views"] = list; var names = views.Length == 0 ? [""] : views;
        for (int n = 0; n < names.Length; n++)
        {
            var id = names[n]; if (id == "" && n > 0) { note($"window {n + 1} has no name, so nothing can open it"); continue; }
            if (names.Take(n).Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            var player = new DemoPlayer(); var s = new SkinSession(package, player) { IsTest = true }; var v = new JsonObject { ["id"] = id }; list.Add(v);
            try
            {
                s.Start(id); var w = s.Windows.First(); await Until(() => w.Core != null, 8000);
                bool handed = false; await Until(() => w.EngineReady, 15000);
                if (!w.EngineReady) { handed = (await Js(w, "!!window.__lab?.handed"))?.GetValue<bool>() == true; if (!handed) v["failed"] = "never finished loading"; }
                v["handedOver"] = handed; await Js(w, $"window.__lab.setViews({JsonSerializer.Serialize(names)})"); await Task.Delay(700);
                if (w.IsPlaced) v["before"] = await Shoot(w, dir, Safe(id) + "-before");
                if (w.EngineReady)
                {
                    await Js(w, "window.__lab.begin(90000)"); var t = DateTime.Now;
                    while ((await Js(w, "window.__lab.done"))?.GetValue<bool>() != true) { if (DateTime.Now - t > TimeSpan.FromSeconds(140)) { v["failed"] = "got stuck while things were pressed: " + await Js(w, "window.__lab.now"); break; } await Task.Delay(150); }
                    if (w.IsPlaced) v["after"] = await Shoot(w, dir, Safe(id) + "-after");
                    // 3. what the player can do to it: the skin's own event handlers run
                    await Js(w, "window.__lab.now='player events'"); foreach (var act in new Func<Task>[] { player.PauseAsync, player.PlayAsync, () => player.SkipAsync(), () => player.SetShuffleAsync(true), () => player.SetRepeatAsync(RepeatMode.Context), () => player.SetVolumeAsync(20), () => player.SetShuffleAsync(false) }) { await act(); await Task.Delay(220); }
                }
                foreach (var (k, x) in (await Js(w, "window.__lab.finish()"))!.AsObject().ToList()) { if (k == "id") continue; v[k] = x?.DeepClone(); }
            }
            catch (Exception ex) { v["failed"] = ex.Message; }
            s.End(false); await Task.Delay(250);
            try { await AgainAsync(package, id, names, v); } catch (Exception ex) { note("second look at " + id + ": " + ex.Message); }
        }
    }

    /// <summary>Opening one part may have covered another for good, so what couldn't be pressed gets one more try in a fresh window.</summary>
    static async Task AgainAsync(SkinPackage package, string id, string[] names, JsonObject v)
    {
        var all = v["controls"]?.AsArray(); var rest = all?.Where(c => c!["out"]?.ToString() is "unreachable" or "untried" or "hidden").Select(c => c!["n"]!.GetValue<int>()).ToList(); if (rest is not { Count: > 0 }) return;
        var s = new SkinSession(package, new DemoPlayer()) { IsTest = true }; s.Start(id); var w = s.Windows.First();
        if (await Until(() => w.EngineReady, 15000))
        {
            await Js(w, $"window.__lab.setViews({JsonSerializer.Serialize(names)})"); await Task.Delay(500); await Js(w, $"window.__lab.begin(40000, {JsonSerializer.Serialize(rest)})");
            if (await Task.Run(async () => { for (int i = 0; i < 400; i++) { await Task.Delay(150); if (await w.Dispatcher.InvokeAsync(() => Js(w, "window.__lab.done")).Task.Unwrap() is { } d && d.GetValue<bool>()) return true; } return false; }))
                foreach (var c in (await Js(w, "window.__lab.result.controls"))!.AsArray().ToList()) for (int i = 0; i < all!.Count; i++) if (all[i]!["n"]!.GetValue<int>() == c!["n"]!.GetValue<int>()) all[i] = c.DeepClone();
        }
        s.End(false); await Task.Delay(250);
    }
}

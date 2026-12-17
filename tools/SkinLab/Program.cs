using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace SkinLab;

/// <summary>
/// SkinLab: how much of each skin works, and which gaps in the player's engine are behind what doesn't. For development only.
///   SkinLab                                              a window to run it and read the report
///   SkinLab run [--skins folder or .wmz, more with |] [--out folder] [--jobs n] [--only text] [--engine engine.js]
///   SkinLab compare runA runB                            what got better or worse from A to B
/// Nothing is sent to Spotify: every skin gets the pretend player, its own empty settings, and windows off screen.
/// </summary>
static class Program
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int process);

    [STAThread]
    static int Main(string[] args)
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        try
        {
            string? Opt(string name) { int i = Array.IndexOf(args, "--" + name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            switch (args.FirstOrDefault())
            {
                case "one":
                    // run by hand, without the batch: never the real settings, and nothing on the screen (set before anything of the player is touched)
                    if (Environment.GetEnvironmentVariable("SKINPLAYER_DATA") == null) { var own = Path.Combine(Path.GetTempPath(), "SkinLab", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(own); Environment.SetEnvironmentVariable("SKINPLAYER_DATA", own); Environment.SetEnvironmentVariable("SKINPLAYER_OFFSCREEN", "1"); }
                    return One.Run(args[1], args[2], Opt("engine"));
                case "run":
                    var dir = Opt("out") ?? NewRunFolder();
                    var run = new Batch(Opt("skins")?.Split('|').SelectMany(s => Directory.Exists(s) ? Directory.GetFiles(s, "*.wmz") : [s]).ToArray() ?? DefaultSkins(), dir, int.TryParse(Opt("jobs"), out var j) ? j : 5, Opt("only"), Opt("engine") is { } e ? Path.GetFullPath(e) : null);
                    run.Progress += Console.WriteLine; run.RunAsync().GetAwaiter().GetResult(); Console.WriteLine(Path.Combine(Path.GetFullPath(dir), "report.html")); return 0;
                case "report": Report.Write(args[1], Batch.Previous(args[1])); return 0;
                case "show": Show.Print(args[1], args[2]); return 0;
                case "compare": Console.WriteLine(Compare.Write(args[1], args[2])); return 0;
                case "picture": new Application().Run(new Picture(args[1], args[2])); return 0; // a page of the report as a .png, off screen
                case null: return new Application().Run(new LabWindow());
                default: Console.WriteLine("SkinLab run [--skins folder] [--out folder] [--jobs n] [--only text] [--engine engine.js]\nSkinLab compare runA runB"); return 1;
            }
        }
        catch (Exception ex) { Console.WriteLine(ex); return 2; }
    }

    /// <summary>The tool's own source folder (found from where it is built), else beside the program.</summary>
    public static string Home { get; } = FindHome();
    static string FindHome() { for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "SkinLab.csproj"))) return d.FullName; return AppContext.BaseDirectory; }
    public static string Runs => Path.Combine(Home, "runs");
    public static string NewRunFolder() => Path.Combine(Runs, DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss"));

    /// <summary>The project's Skins folder, and the Skins folder of every build that has added ones.</summary>
    public static string[] DefaultSkins()
    {
        var project = Path.GetFullPath(Path.Combine(Home, "..", "..")); var list = new List<string> { Path.Combine(project, "..", "Skins") };
        var bin = Path.Combine(project, "src", "SkinPlayer", "bin");
        if (Directory.Exists(bin)) list.AddRange(Directory.GetDirectories(bin).Select(d => Path.Combine(d, "Skins")).Where(d => Directory.Exists(d) && Directory.EnumerateFiles(d, "*.wmz").Any()));
        return [.. list.Select(Path.GetFullPath).Where(Directory.Exists)];
    }
}

/// <summary>Runs many skins, each in a process of its own: one that hangs or crashes can't spoil the others.</summary>
sealed class Batch(string[] from, string dir, int jobs, string? only, string? engine)
{
    public event Action<string>? Progress;
    public CancellationToken Stop { get; init; }

    public async Task RunAsync()
    {
        dir = Path.GetFullPath(dir); Directory.CreateDirectory(dir); var watch = Stopwatch.StartNew(); var seen = new HashSet<string>(); var skins = new List<string>();
        foreach (var f in from.SelectMany(p => File.Exists(p) ? new[] { p } : [.. Directory.GetFiles(p, "*.wmz").Order()]))
            if ((only == null || Path.GetFileName(f).Contains(only, StringComparison.OrdinalIgnoreCase)) && seen.Add(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))))) skins.Add(f); // the same file twice counts once
        Progress?.Invoke($"{skins.Count} skins, {jobs} at a time"); int done = 0; var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var todo = skins.Select(f => { var n = Path.GetFileNameWithoutExtension(f); while (!names.Add(n)) n += " (2)"; return (File: f, Out: Path.Combine(dir, "skins", n)); }).ToList();
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = jobs, CancellationToken = Stop }, async (s, stop) =>
        {
            Directory.CreateDirectory(s.Out); var data = Path.Combine(Path.GetTempPath(), "SkinLab", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(data); var t = Stopwatch.StartNew(); string? bad = null;
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true }; foreach (var a in new[] { "one", s.File, s.Out }) start.ArgumentList.Add(a); if (engine != null) { start.ArgumentList.Add("--engine"); start.ArgumentList.Add(engine); }
            start.Environment["SKINPLAYER_DATA"] = data; start.Environment["SKINPLAYER_OFFSCREEN"] = "1";
            using (var p = Process.Start(start)!)
                try { using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop); limit.CancelAfter(TimeSpan.FromMinutes(15)); await p.WaitForExitAsync(limit.Token); if (p.ExitCode != 0) bad = $"the test ended with code {p.ExitCode}"; }
                catch (OperationCanceledException) { try { p.Kill(true); } catch { } bad = "took longer than 15 minutes"; }
            var file = Path.Combine(s.Out, "result.json");
            if (!File.Exists(file)) File.WriteAllText(file, new JsonObject { ["name"] = Path.GetFileNameWithoutExtension(s.File), ["file"] = s.File, ["failed"] = bad ?? "no result" }.ToJsonString());
            for (int i = 0; i < 10; i++) try { Directory.Delete(data, true); break; } catch { await Task.Delay(500, CancellationToken.None); } // the browser lets go of its files a moment later
            Progress?.Invoke($"{Interlocked.Increment(ref done)}/{todo.Count} {Path.GetFileName(s.Out)}, {t.Elapsed.TotalSeconds:0} s{(bad == null ? "" : " — " + bad)}");
        });
        File.WriteAllText(Path.Combine(dir, "run.json"), JsonSerializer.Serialize(new { at = DateTime.Now, seconds = (int)watch.Elapsed.TotalSeconds, skins = todo.Count, jobs, engine }));
        var before = Previous(dir); Report.Write(dir, before); if (before != null) Compare.Write(before, dir);
        Progress?.Invoke($"done in {watch.Elapsed:m\\:ss}");
    }

    /// <summary>The run before this one in the same place, with at least as many skins.</summary>
    public static string? Previous(string dir)
    {
        dir = Path.GetFullPath(dir); int Count(string d) => Directory.Exists(Path.Combine(d, "skins")) ? Directory.GetDirectories(Path.Combine(d, "skins")).Length : 0; int n = Count(dir);
        return Directory.GetParent(dir) is { Exists: true } up ? up.GetDirectories().Where(d => string.CompareOrdinal(d.Name, Path.GetFileName(dir)) < 0 && File.Exists(Path.Combine(d.FullName, "run.json")) && Count(d.FullName) >= n).OrderBy(d => d.Name).LastOrDefault()?.FullName : null;
    }
}

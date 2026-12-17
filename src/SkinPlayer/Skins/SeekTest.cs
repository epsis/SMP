using System.Net;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using SkinPlayer.Spotify;

namespace SkinPlayer.Skins;

/// <summary>"--synctest &lt;folder&gt;": the seek bar's clock with the wrong reports Spotify sends, and the update check with made-up answers. No network.</summary>
public static class SeekTest
{
    public static async Task RunAsync(string dir)
    {
        Directory.CreateDirectory(dir); var log = new StringBuilder(); void Is(string what, bool ok, object? seen = null) { log.AppendLine($"{(ok ? "ok " : "BAD")} {what} {seen}"); File.WriteAllText(Path.Combine(dir, "synctest.txt"), log.ToString()); }
        try
        {
            var t0 = DateTimeOffset.Now; DateTimeOffset At(double s) => t0.AddSeconds(s); TimeSpan S(double s) => TimeSpan.FromSeconds(s);
            PlaybackClock New() { var c = new PlaybackClock(); c.SetPlaying(true, At(0)); c.Report(S(10), S(200), At(0), At(0), true); return c; }
            string Say(PlaybackClock c, double s) => $"{c.Current.Live(At(s)).TotalSeconds:0.0}/{c.Current.Duration.TotalSeconds:0}";
            bool Shows(PlaybackClock c, double s, double pos, double dur) => Math.Abs(c.Current.Live(At(s)).TotalSeconds - pos) < 1.1 && c.Current.Duration == S(dur);

            var c = New(); c.SeekTo(S(120), At(5)); c.Report(S(15.2), S(200), At(5.1), At(5.2), true); Is("old position after a seek", Shows(c, 5.3, 120.3, 200), Say(c, 5.3));
            c.Report(S(120.5), S(200), At(5.5), At(5.5), true); c.Report(S(121), S(93), At(6), At(6), true); Is("wrong length after the seek was confirmed", Shows(c, 6, 121, 200), Say(c, 6));
            c.Report(S(122), S(200), At(7), At(7), true); Is("right length again", Shows(c, 7, 122, 200), Say(c, 7));
            c = New(); c.Report(S(15), S(93), At(5), At(5), true); Is("wrong length without a seek", Shows(c, 5, 15, 200), Say(c, 5)); c.Report(S(16), S(93), At(6), At(6), true); c.Report(S(18), S(93), At(8), At(8), true); Is("a length that stays is believed", Shows(c, 8, 18, 93), Say(c, 8));
            c = New(); c.SeekTo(S(120), At(5)); c.NewTrack(At(6)); c.Report(S(0), S(150), At(6), At(6), true); Is("another track right after a seek", Shows(c, 6, 0, 150), Say(c, 6));
            c = New(); c.Report(S(0), S(150), At(5), At(5), true); c.NewTrack(At(5.1)); c.Report(S(0.1), S(150), At(5.1), At(5.1), false); Is("its times come before its title", Shows(c, 5.1, 0.1, 150), Say(c, 5.1));
            c = New(); c.NewTrack(At(5)); c.Report(S(0), S(150), At(5), At(5), true); c.SeekTo(S(60), At(6)); c.Report(S(60), S(93), At(6.2), At(6.2), true); Is("seek at the start of a track", Shows(c, 6.2, 60, 150), Say(c, 6.2));

            string Json(string tag, string page) => $"{{\"tag_name\":\"{tag}\",\"html_url\":\"{page}\"}}"; var mine = new Version(1, 4, 0, 0);
            var r = Updates.Read(Json("v1.5.0", "https://github.com/a/b/releases/tag/v1.5.0"), "a/b"); Is("newer version", r != null && Updates.Newer(r.Version, mine) && r.Page.EndsWith("v1.5.0"), r);
            Is("same and older", !Updates.Newer(Updates.Read(Json("1.4", ""), "a/b")!.Version, mine) && !Updates.Newer(Updates.Read(Json("v1.3.9", ""), "a/b")!.Version, mine) && Updates.Newer(Updates.Read(Json("v1.10.0", ""), "a/b")!.Version, mine));
            Is("links to Spotify", SpotifyBridge.LinkFor("spotify:track:4uLU6h") == "spotify:track:4uLU6h" && SpotifyBridge.LinkFor("file:///C:/x.mp3") == "spotify:" && SpotifyBridge.LinkFor(null) == "spotify:" && SpotifyBridge.LinkFor("spotify:track:1\" /x") == "spotify:");
            Is("other tags", Updates.Read(Json("SMP_v1.4.0", ""), "a/b")!.Version == new Version(1, 4, 0) && Updates.Read(Json("SMP v1.5", ""), "a/b")!.Version == new Version(1, 5, 0));
            Is("a page elsewhere isn't opened", Updates.Read(Json("v9.0.0", "https://evil.example/a/b"), "a/b")!.Page == "https://github.com/a/b/releases"); Is("an odd tag", Updates.Read(Json("latest", ""), "a/b") == null);
            Is("once a day", Updates.Due(true, At(-90000), At(0)) && !Updates.Due(true, At(-3600), At(0)) && !Updates.Due(false, default, At(0)));
            var h = new Fake(); var n = await Updates.NewestAsync("a/b", h); Is("the question", h.Asked == "https://api.github.com/repos/a/b/releases/latest" && h.Agent == "SkinPlayer" && n?.Version == new Version(2, 0, 0), h.Asked + " as " + h.Agent); h.Status = HttpStatusCode.NotFound; Is("no release yet", await Updates.NewestAsync("a/b", h) == null);
            Is("what the button says", Updates.Say(null).Text == "No published releases yet." && Updates.Say(n).Page != null && Updates.Say(Updates.Read(Json("v" + Updates.Mine.ToString(3), ""), "a/b")) == ("You have the newest version.", null));
            var w = Updates.Notice(n!); w.Show(); await Task.Delay(600); var v = (FrameworkElement)w.Content; var b = new RenderTargetBitmap((int)v.ActualWidth, (int)v.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); b.Render(w); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(dir, "notice.png"))) e.Save(f); Is("notice", !w.IsActive, $"{v.ActualWidth:0}x{v.ActualHeight:0}"); w.Close();
            if (Environment.GetEnvironmentVariable("SKINPLAYER_DATA") != null)
            {   // signing out deletes what came from Spotify; only ever in a test folder
                Directory.CreateDirectory(Log.Folder); string F(string n) => Path.Combine(Log.Folder, n);
                File.WriteAllBytes(F("spotify-token.bin"), System.Security.Cryptography.ProtectedData.Protect("made-up"u8.ToArray(), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
                File.WriteAllText(F("queue.json"), "[{\"Title\":\"A\",\"Artist\":\"B\",\"Uri\":\"spotify:track:1\"},{\"Title\":\"Mine\",\"Artist\":\"C\",\"Uri\":\"file:///C:/x.mp3\"}]");
                Settings.Current.LastDevice = "d1"; Log.Write("old \"A\"");
                using (var bridge = new SpotifyBridge())
                {
                    bool before = bridge.Auth.IsSignedIn && bridge.Held.Items.Count == 2; bridge.Auth.SignOut();
                    Is("signing out", before && !File.Exists(F("spotify-token.bin")) && bridge.Held.Items is [{ Title: "Mine" }] && !File.ReadAllText(F("queue.json")).Contains("spotify:") && Settings.Current.LastDevice == null && !File.ReadAllText(F("log.txt")).Contains("old"), before);
                }
                File.WriteAllText(F("log.txt"), string.Concat(Enumerable.Repeat("a line of the log\n", 70000)) + "last\n"); Log.Trim(); var cut = File.ReadAllText(F("log.txt")); Is("a long log is cut", cut.Length < 210000 && cut.StartsWith("a line") && cut.EndsWith("last\n"), cut.Length);
            }
            foreach (var n2 in new[] { Agreements.Privacy, Agreements.Terms, Agreements.Licence }) { var a = Agreements.Make(n2); a.WindowStartupLocation = WindowStartupLocation.Manual; a.Left = -20000; a.ShowActivated = a.ShowInTaskbar = false; a.Show(); await Task.Delay(400); var av = (FrameworkElement)a.Content; var ab = new RenderTargetBitmap((int)av.ActualWidth, (int)av.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); ab.Render(a); var ae = new PngBitmapEncoder(); ae.Frames.Add(BitmapFrame.Create(ab)); using (var f = File.Create(Path.Combine(dir, n2 + ".png"))) ae.Save(f); a.Close(); }
            log.AppendLine("done"); File.WriteAllText(Path.Combine(dir, "synctest.txt"), log.ToString());
        }
        catch (Exception ex) { Is("failed", false, ex); }
    }
    sealed class Fake : HttpMessageHandler
    {
        public string Asked = "", Agent = ""; public HttpStatusCode Status = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) { Asked = r.RequestUri!.ToString(); Agent = r.Headers.UserAgent.ToString(); return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent("{\"tag_name\":\"v2.0.0\",\"html_url\":\"https://github.com/a/b/releases/tag/v2.0.0\"}") }); }
    }
}

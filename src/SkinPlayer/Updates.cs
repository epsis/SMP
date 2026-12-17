using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SkinPlayer;

/// <summary>
/// Tells when there is a new version: asks GitHub for the newest release, once a day at most, and shows a small notice with a link
/// to its page. It never downloads or installs anything. A release's tag holds its version: "v1.5.0", "SMP_v1.5.0" or "1.5.0".
/// </summary>
public static class Updates
{
    /// <summary>Where the releases are, as "owner/name" on GitHub. While this is empty nothing is asked.</summary>
    public static readonly string Repo = "epsis/SMP";

    public sealed record Release(Version Version, string Page);
    public static Version Mine => typeof(Updates).Assembly.GetName().Version ?? new(0, 0, 0);

    /// <summary>The newest release in GitHub's answer, or null when there is none or it looks odd.</summary>
    internal static Release? Read(string json, string repo)
    {
        using var d = JsonDocument.Parse(json); var r = d.RootElement; if (r.ValueKind != JsonValueKind.Object) return null;
        string Text(string n) => r.TryGetProperty(n, out var x) && x.ValueKind == JsonValueKind.String ? x.GetString()! : "";
        var tag = System.Text.RegularExpressions.Regex.Match(Text("tag_name"), @"\d+\.\d+(\.\d+)?"); if (!tag.Success || !Version.TryParse(tag.Value, out var v)) return null;
        var page = Text("html_url"); // only ever a page of the project itself
        return new(new(v.Major, v.Minor, Math.Max(0, v.Build)), page.StartsWith($"https://github.com/{repo}/", StringComparison.OrdinalIgnoreCase) ? page : $"https://github.com/{repo}/releases");
    }
    internal static bool Newer(Version a, Version mine) => a > new Version(mine.Major, mine.Minor, Math.Max(0, mine.Build));

    internal static async Task<Release?> NewestAsync(string repo, HttpMessageHandler? handler = null)
    {
        using var http = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SkinPlayer"); http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json"); // GitHub wants a name; it gets no more than this
        using var a = await http.GetAsync($"https://api.github.com/repos/{repo}/releases/latest");
        if (a.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // nothing released yet
        a.EnsureSuccessStatusCode(); return Read(await a.Content.ReadAsStringAsync(), repo);
    }

    /// <summary>The button in Options: what to say, and the page of a newer version.</summary>
    public static async Task<(string Text, string? Page)> AskAsync()
    {
        if (Repo == "") return ("SMP has no download page yet, so there is nowhere to look.", null);
        try
        {
            var r = await NewestAsync(Repo); Settings.Current.UpdateCheckedAt = DateTimeOffset.Now; Settings.Current.Save();
            return Say(r);
        }
        catch (Exception ex) { Log.Write("updates: " + ex.Message); return ("GitHub couldn't be reached. Try again later.", null); }
    }

    internal static (string Text, string? Page) Say(Release? r) => r == null ? ("No published releases yet.", null) : Newer(r.Version, Mine) ? ($"Version {r.Version} is out.", r.Page) : ("You have the newest version.", null);
    internal static bool Due(bool on, DateTimeOffset last, DateTimeOffset now) => on && (now - last >= TimeSpan.FromDays(1) || last > now);

    /// <summary>At start. Each new version is mentioned once.</summary>
    public static async Task DailyAsync()
    {
        var my = Settings.Current; if (Repo == "" || !Due(my.CheckUpdates, my.UpdateCheckedAt, DateTimeOffset.Now)) return;
        try
        {
            var r = await NewestAsync(Repo); my.UpdateCheckedAt = DateTimeOffset.Now;
            bool tell = r != null && Newer(r.Version, Mine) && my.UpdateTold != r.Version.ToString(); if (tell) my.UpdateTold = r!.Version.ToString();
            my.Save(); if (tell) Notice(r!).Show();
        }
        catch (Exception ex) { Log.Write("updates: " + ex.Message); }
    }

    internal static Hyperlink Link(string text, string page)
    {
        var l = new Hyperlink(new Run(text)) { Foreground = new SolidColorBrush(Color.FromRgb(0x9C, 0xC3, 0xF0)), ToolTip = page };
        l.Click += (_, _) => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true }); } catch (Exception ex) { Log.Write("open link: " + ex.Message); } };
        return l;
    }

    /// <summary>A small window in the corner of the screen. It takes no focus and goes away by itself.</summary>
    internal static Window Notice(Release r)
    {
        var p = new StackPanel { Margin = new Thickness(16, 12, 16, 14) };
        p.Children.Add(new TextBlock { Text = $"SMP {r.Version} is out", FontSize = 15, FontWeight = FontWeights.SemiBold });
        p.Children.Add(new TextBlock { Text = $"You have {Mine.ToString(3)}.", Opacity = 0.75, Margin = new Thickness(0, 2, 0, 8) });
        var row = new DockPanel(); p.Children.Add(row); var later = new Button { Content = "Close", Padding = new Thickness(12, 3, 12, 3) }; DockPanel.SetDock(later, Dock.Right); row.Children.Add(later);
        var link = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) }; var go = Link("See what's new and download it", r.Page); link.Inlines.Add(go); row.Children.Add(link);
        var w = new Window { Title = "SMP update", Content = new Border { BorderBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55)), BorderThickness = new Thickness(1), Child = p }, Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)), Foreground = Brushes.White,
            FontFamily = new FontFamily("Segoe UI"), FontSize = 13, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, ShowInTaskbar = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
        w.Loaded += async (_, _) =>
        {
            if (Environment.GetEnvironmentVariable("SKINPLAYER_OFFSCREEN") != "1") { var a = SystemParameters.WorkArea; w.Left = a.Right - w.ActualWidth - 16; w.Top = a.Bottom - w.ActualHeight - 16; }
            await Task.Delay(TimeSpan.FromSeconds(30)); while (w.IsMouseOver) await Task.Delay(1000); w.Close();
        };
        later.Click += (_, _) => w.Close(); go.Click += (_, _) => w.Close(); return w;
    }
}

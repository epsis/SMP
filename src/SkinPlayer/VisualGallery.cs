using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using SkinPlayer.Skins;
using SkinPlayer.Visuals;

namespace SkinPlayer;

/// <summary>Where visualisers are looked at, starred and chosen. Its page is Engine\chooser.html. Lives in <see cref="Customise"/>.</summary>
public sealed class VisualGallery : UserControl
{
    // the composition kind, so that files dropped on it reach the Customise window like everywhere else
    readonly WebView2CompositionControl _web = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x1E, 0x1E, 0x1E), AllowExternalDrop = false };
    readonly Func<string?> _current; bool _shown;
    public CoreWebView2 Core => _web.CoreWebView2;
    /// <summary>The user wants this one.</summary>
    public event Action<string>? Picked;

    public VisualGallery(Func<string?> current)
    {
        _current = current; Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)); Content = _web;
        Loaded += async (_, _) => { if (_started) return; _started = true; try { await StartAsync(); } catch (Exception ex) { Log.Write("visualiser chooser: " + ex.Message); } };
    }
    bool _started;
    public bool Ready => _shown;

    public void Stop() { VisualLibrary.Changed -= OnLibrary; AudioFeed.Forget(_web.CoreWebView2); Originals.Forget(_web.CoreWebView2); _web.Dispose(); }

    /// <summary>Looks through the folders again and shows these new ones.</summary>
    public async Task ShowNewAsync(IEnumerable<string> files)
    {
        await Task.Run(VisualLibrary.Scan);
        var ids = files.SelectMany(f => VisualLibrary.All.Where(v => v.File != null && (v.File.Equals(f, StringComparison.OrdinalIgnoreCase) || v.File.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))).Select(v => v.Id).ToList();
        if (ids.Count == 0) return; _new = ids; if (_shown) SendNew();
    }
    List<string>? _new;
    void SendNew() { if (_new == null) return; Core.PostWebMessageAsJson(new JsonObject { ["t"] = "new", ["ids"] = new JsonArray([.. _new.Select(i => (JsonNode)i)]) }.ToJsonString()); _new = null; }

    async Task StartAsync()
    {
        var scan = Task.Run(VisualLibrary.Scan); await _web.EnsureCoreWebView2Async(await SkinSession.PlainEnvironmentAsync()); await scan; var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = core.Settings.AreDevToolsEnabled = core.Settings.AreBrowserAcceleratorKeysEnabled = core.Settings.IsStatusBarEnabled = core.Settings.IsZoomControlEnabled = false;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => SkinWindow.Serve(core, e, name => name.StartsWith("/viz/") ? VisualLibrary.Read(name[5..]) : name.StartsWith("/thumb/") ? VisualLibrary.Thumb(name[7..]) : null);
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith("https://skin.local/engine/")) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true; core.WebMessageReceived += OnMessage; core.ProcessFailed += (_, e) => Log.Write("visualiser chooser: " + e.ProcessFailedKind);
        VisualLibrary.Changed += OnLibrary; if (Window.GetWindow(this) is { } win) await WebTips.AttachAsync(_web, win); core.Navigate("https://skin.local/engine/chooser.html");
    }

    void OnLibrary() => Dispatcher.BeginInvoke(() => { if (_shown) SendList(); });
    void SendList() => Core.PostWebMessageAsJson(new JsonObject { ["t"] = "list", ["items"] = new JsonArray([.. VisualLibrary.All.Select(v => (JsonNode)v.Json(VisualLibrary.IsFavourite(v.Id)))]), ["current"] = _current(), ["every"] = Settings.Current.VisualSeconds }.ToJsonString());

    void OnMessage(object? s, CoreWebView2WebMessageReceivedEventArgs e)
    {
        var m = JsonNode.Parse(e.WebMessageAsJson)!; string Id() => m["id"]?.ToString() ?? ""; double N(string k) => m[k]?.GetValue<double>() ?? 0;
        switch (m["t"]?.ToString())
        {
            case "ready": AudioFeed.Share(Core); _shown = true; SendList(); SendNew(); break;
            case "star": VisualLibrary.SetFavourite(Id(), m["on"]!.GetValue<bool>(), OnLibrary); break;
            case "use": Picked?.Invoke(Id()); break;
            case "every": Settings.Current.VisualSeconds = Math.Clamp((int)N("s"), 0, 3600); Settings.Current.Save(); VisualLibrary.Tell(OnLibrary); break;
            case "thumb": VisualLibrary.SaveThumb(Id(), Convert.FromBase64String(m["data"]!.ToString())); break;
            case "vizAlive": AudioFeed.Want(); break;
            case "film": Originals.Show(Core, Id(), (int)N("w"), (int)N("h"), m["demo"]?.GetValue<bool>() == true); break;
            case "folders": FolderMenu(N("x"), N("y")); break;
        }
    }

    void FolderMenu(double x, double y)
    {
        var menu = new ContextMenu { PlacementTarget = _web, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, HorizontalOffset = x, VerticalOffset = y }; var mine = Settings.Current.VisualFolders;
        MenuItem Item(string text, Action a) { var i = new MenuItem { Header = new TextBlock { Text = text, Foreground = Brushes.Black } }; i.Click += (_, _) => a(); return i; }
        void Again() { Settings.Current.Save(); Task.Run(VisualLibrary.Scan); }
        menu.Items.Add(Item("Add a folder…", () =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder with .milk presets" };
            if (pick.ShowDialog(Window.GetWindow(this)) == true && !mine.Contains(pick.FolderName, StringComparer.OrdinalIgnoreCase)) { mine.Add(pick.FolderName); Again(); }
        }));
        menu.Items.Add(Item("Look for new files", Again)); menu.Items.Add(new Separator());
        foreach (var f in mine.ToList())
        {
            var i = new MenuItem { Header = new TextBlock { Text = f, Foreground = Brushes.Black } };
            i.Items.Add(Item("Open this folder", () => System.Diagnostics.Process.Start("explorer.exe", $"\"{f}\""))); i.Items.Add(Item("Stop showing this folder", () => { mine.Remove(f); Again(); })); menu.Items.Add(i);
        }
        menu.IsOpen = true;
    }
}

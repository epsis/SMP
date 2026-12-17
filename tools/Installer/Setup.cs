// The installer and the uninstaller of SMP: one source, built twice by build.sh with the C# compiler that comes with Windows
// (so C# 5). The installer has the program inside (payload.zip); the uninstaller is the same without it.
// Everything is for the current user: no administrator rights. Files the user has are never touched: only what files.txt lists goes.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("SMP Setup")]
[assembly: AssemblyProduct("SMP")]
[assembly: AssemblyVersion(Setup.Version + ".0")]

static class Setup
{
    public const string Version = "1.4.0";
    const string List = "files.txt", Marker = "installed.txt", ProgId = "SkinPlayer.wmz";
    // --test <folder>: everything, the registry keys too, goes to places of its own
    static string _test;
    static string Local { get { return _test ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); } }
    public static string Program { get { return Path.Combine(Local, "Programs", "SkinPlayer"); } }
    public static string Data { get { return Path.Combine(Local, "SkinPlayer"); } }
    static string Exe { get { return Path.Combine(Program, "SkinPlayer.exe"); } }
    static string Menu { get { return Path.Combine(_test != null ? Path.Combine(_test, "Start") : Environment.GetFolderPath(Environment.SpecialFolder.Programs), "SMP.lnk"); } }
    // before 1.4.0 the program was called Skin Player: its shortcuts are replaced
    static string Before(string link) { return Path.Combine(Path.GetDirectoryName(link), "Skin Player.lnk"); }
    static string Desktop { get { return Path.Combine(_test != null ? Path.Combine(_test, "Desktop") : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "SMP.lnk"); } }
    static string Root { get { return _test != null ? @"Software\SkinPlayerSetupTest\" : @"Software\"; } }
    static string UninstallKey { get { return Root + @"Microsoft\Windows\CurrentVersion\Uninstall\SkinPlayer"; } }
    static string Classes { get { return Root + @"Classes\"; } }

    [STAThread]
    static int Main(string[] args)
    {
        int t = Array.IndexOf(args, "--test"); if (t >= 0 && t + 1 < args.Length) { _test = Path.GetFullPath(args[t + 1]); Directory.CreateDirectory(_test); }
        bool quiet = args.Contains("--quiet"), remove = Payload() == null;
        if (remove && !args.Contains("--from-temp")) return FromTemp(args);
        if (quiet)
        {
            try { if (remove) Uninstall(args.Contains("--data")); else Install(args.Contains("--desktop"), args.Contains("--wmz"), null); return 0; }
            catch (Exception ex) { if (_test != null) File.WriteAllText(Path.Combine(_test, "error.txt"), ex.ToString()); return 1; }
        }
        Application.EnableVisualStyles();
        int pic = Array.IndexOf(args, "--picture"); if (pic >= 0) { using (var w = new Window(args.Contains("--remove")) { StartPosition = FormStartPosition.Manual, Location = new Point(-9000, -9000), ShowInTaskbar = false }) { w.Show(); Application.DoEvents(); using (var b = new Bitmap(w.Width, w.Height)) { w.DrawToBitmap(b, new Rectangle(0, 0, w.Width, w.Height)); b.Save(args[pic + 1]); } } return 0; } Application.Run(new Window(remove)); return 0;
    }

    static Stream Payload() { return Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"); }

    /// <summary>A program can't delete itself: the uninstaller goes on from a copy in the temp folder.</summary>
    static int FromTemp(string[] args)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SkinPlayer-uninstall-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, "Uninstall.exe"); File.Copy(Application.ExecutablePath, copy);
        Process.Start(new ProcessStartInfo(copy, string.Join(" ", args.Select(a => "\"" + a.TrimEnd('\\') + "\"")) + " --from-temp") { UseShellExecute = false, WorkingDirectory = dir });
        return 0; // not waiting: this one has to be gone before its file can be
    }

    public static bool Installed { get { return File.Exists(Path.Combine(Program, Marker)); } }
    public static bool HasWebView()
    {
        const string id = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
        foreach (var k in new[] { @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\" + id, @"HKEY_LOCAL_MACHINE\SOFTWARE\" + id, @"HKEY_CURRENT_USER\Software\" + id })
        { var v = Registry.GetValue(k, "pv", null) as string; if (!string.IsNullOrEmpty(v) && v != "0.0.0.0") return true; }
        return false;
    }

    /// <summary>The installed SMP is open (another copy of it elsewhere doesn't matter).</summary>
    public static bool Running()
    {
        foreach (var p in Process.GetProcessesByName("SkinPlayer"))
            try { if (string.Equals(p.MainModule.FileName, Exe, StringComparison.OrdinalIgnoreCase)) return true; } catch { }
        return false;
    }
    static void MustBeClosed() { if (Running()) throw new IOException("SMP is open. Close it first, then try again."); }

    static string Inside(string rel)
    {
        var full = Path.GetFullPath(Path.Combine(Program, rel));
        if (!full.StartsWith(Program + "\\", StringComparison.OrdinalIgnoreCase)) throw new IOException("Odd file name: " + rel);
        return full;
    }
    static List<string> Listed() { var f = Path.Combine(Program, List); return File.Exists(f) ? File.ReadAllLines(f).Where(l => l.Trim() != "").ToList() : new List<string>(); }

    public static void Install(bool desktop, bool wmz, Action<int> progress)
    {
        MustBeClosed();
        // everything is unpacked beside the old version first, so a full disk or a damaged download leaves that one as it was
        var fresh = Program + ".new"; if (Directory.Exists(fresh)) Directory.Delete(fresh, true); Directory.CreateDirectory(fresh);
        var names = new List<string>();
        try
        {
            using (var zip = new ZipArchive(Payload(), ZipArchiveMode.Read))
            {
                var all = zip.Entries.Where(e => e.Name != "").ToList(); int n = 0;
                foreach (var e in all)
                {
                    var rel = e.FullName.Replace('/', '\\'); Inside(rel); var to = Path.Combine(fresh, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)); e.ExtractToFile(to, true); names.Add(rel);
                    if (progress != null) progress(++n * 90 / all.Count);
                }
            }
            MustBeClosed();
            Directory.CreateDirectory(Program);
            var old = Listed(); File.WriteAllLines(Path.Combine(Program, List), old.Union(names).Union(new[] { List, Marker })); // stopped halfway: the uninstaller still knows everything
            foreach (var rel in names) { var to = Inside(rel); Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to)) File.Delete(to); File.Move(Path.Combine(fresh, rel), to); }
            names.Add(List); names.Add(Marker);
            foreach (var rel in old.Except(names, StringComparer.OrdinalIgnoreCase)) { var f = Inside(rel); if (File.Exists(f)) File.Delete(f); }
            File.WriteAllText(Path.Combine(Program, Marker), "SMP " + Version + "\r\nInstalled copy: settings, added skins and visualisers are in %LOCALAPPDATA%\\SkinPlayer.\r\n");
            File.WriteAllLines(Path.Combine(Program, List), names);
        }
        finally { try { Directory.Delete(fresh, true); } catch { } }
        foreach (var l in new[] { Menu, Desktop }) { var b = Before(l); if (File.Exists(b) && Ours(b)) { File.Delete(b); if (l == Desktop) desktop = true; } }
        Shortcut(Menu); if (desktop) Shortcut(Desktop);
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            var un = "\"" + Path.Combine(Program, "Uninstall.exe") + "\"";
            k.SetValue("DisplayName", "SMP"); k.SetValue("DisplayVersion", Version); k.SetValue("Publisher", "SMP"); k.SetValue("DisplayIcon", Exe);
            k.SetValue("InstallLocation", Program); k.SetValue("UninstallString", un); k.SetValue("QuietUninstallString", un + " --quiet"); k.SetValue("NoModify", 1); k.SetValue("NoRepair", 1);
            k.SetValue("EstimatedSize", (int)(names.Sum(f => new FileInfo(Inside(f)).Length) / 1024));
        }
        if (wmz) Associate(); if (progress != null) progress(100);
    }

    static void Shortcut(string at)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(at)); var type = Type.GetTypeFromProgID("WScript.Shell"); object shell = Activator.CreateInstance(type);
        var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { at }); var lt = link.GetType();
        Action<string, object> set = (n, v) => lt.InvokeMember(n, BindingFlags.SetProperty, null, link, new[] { v });
        set("TargetPath", Exe); set("WorkingDirectory", Program); set("Description", "SMP"); lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }

    static void Associate()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(Classes + ProgId)) k.SetValue("", "Windows Media Player skin");
        using (var k = Registry.CurrentUser.CreateSubKey(Classes + ProgId + @"\shell\open\command")) k.SetValue("", "\"" + Exe + "\" \"%1\"");
        using (var k = Registry.CurrentUser.CreateSubKey(Classes + @".wmz\OpenWithProgids")) k.SetValue(ProgId, "");
        using (var k = Registry.CurrentUser.CreateSubKey(Classes + ".wmz"))
        { var was = k.GetValue("") as string; if (was != ProgId) { if (was != null) k.SetValue("SkinPlayer.before", was); k.SetValue("", ProgId); } }
        Tell();
    }
    static void Unassociate()
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Classes + ".wmz", true)) if (k != null)
        {
            if (k.GetValue("") as string == ProgId) { var was = k.GetValue("SkinPlayer.before") as string; if (was != null) k.SetValue("", was); else k.DeleteValue("", false); }
            k.DeleteValue("SkinPlayer.before", false);
        }
        using (var k = Registry.CurrentUser.OpenSubKey(Classes + @".wmz\OpenWithProgids", true)) if (k != null) k.DeleteValue(ProgId, false);
        Registry.CurrentUser.DeleteSubKeyTree(Classes + ProgId, false); Tell();
    }
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int what, uint flags, IntPtr a, IntPtr b);
    static void Tell() { if (_test == null) SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); }

    public static void Uninstall(bool data)
    {
        MustBeClosed();
        var files = Listed(); if (files.Count == 0) throw new IOException("SMP isn't installed here: " + Program);
        foreach (var rel in files.Where(f => f != List)) { var f = Inside(rel); for (int i = 0; File.Exists(f); i++) try { File.Delete(f); } catch (Exception) { if (i > 20) throw; Thread.Sleep(250); } }
        File.Delete(Inside(List));
        foreach (var d in Directory.GetDirectories(Program, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length)) if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
        if (!Directory.EnumerateFileSystemEntries(Program).Any()) Directory.Delete(Program); // files of the user's own stay
        foreach (var l in new[] { Menu, Desktop, Before(Menu), Before(Desktop) }) if (File.Exists(l) && Ours(l)) File.Delete(l);
        Unassociate(); Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        if (data && Directory.Exists(Data)) Directory.Delete(Data, true);
    }
    static bool Ours(string at)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell"); var link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, Activator.CreateInstance(type), new object[] { at });
            return string.Equals(link.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string, Exe, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
    public static void Start() { Process.Start(new ProcessStartInfo(Exe) { WorkingDirectory = Program, UseShellExecute = true }); }
}

class Window : Form
{
    readonly bool _remove; readonly Label _text; readonly CheckBox _one, _two; readonly Button _go, _close; readonly ProgressBar _bar; readonly LinkLabel _web; bool _busy, _done;

    public Window(bool remove)
    {
        _remove = remove; AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; Text = remove ? "Uninstall SMP" : "SMP Setup"; Font = new Font("Segoe UI", 10); BackColor = Color.FromArgb(0x1E, 0x1E, 0x1E); ForeColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen; ClientSize = new Size(500, 300);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Add(new Label { Text = remove ? "Uninstall SMP" : "SMP", Font = new Font("Segoe UI Semibold", 16), AutoSize = true, Location = new Point(22, 18) });
        _text = Add(new Label { Location = new Point(24, 60), Size = new Size(452, 70) });
        _one = Add(new CheckBox { Location = new Point(26, 134), Size = new Size(450, 26) }); _two = Add(new CheckBox { Location = new Point(26, 162), Size = new Size(450, 26), Visible = !remove });
        _web = Add(new LinkLabel { Location = new Point(24, 192), Size = new Size(452, 40), LinkColor = Color.FromArgb(0x1D, 0xB9, 0x54), Visible = false });
        _bar = Add(new ProgressBar { Location = new Point(26, 222), Size = new Size(448, 10), Visible = false });
        _go = Add(Button(remove ? "Uninstall" : Setup.Installed ? "Update" : "Install", 268, true)); _close = Add(Button("Cancel", 376, false)); AcceptButton = _go; CancelButton = _close;
        if (remove) { _text.Text = "This removes the program and its shortcuts. Your own music files and skins elsewhere on this PC stay as they are."; _one.Text = "Also delete my settings, and skins I added to SMP"; }
        else
        {
            _text.Text = (Setup.Installed ? "SMP is installed already. This puts version " + Setup.Version + " in its place and keeps your settings and skins." : "Version " + Setup.Version + ". It is installed for you only, in\n" + Setup.Program);
            _one.Text = "Put a shortcut on the desktop"; _two.Text = "Open .wmz skin files with SMP";
            if (!Setup.HasWebView()) { _web.Text = "Skins need Microsoft's free WebView2 Runtime, which this PC doesn't have. Get it from Microsoft (\"Evergreen Bootstrapper\")."; _web.Visible = true; }
        }
        _web.LinkClicked += delegate { Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/"); };
        _close.Click += delegate { Close(); }; _go.Click += delegate { Go(); }; FormClosing += (s, e) => { if (_busy) e.Cancel = true; };
    }

    T Add<T>(T c) where T : Control { Controls.Add(c); return c; }
    static Button Button(string text, int x, bool main)
    {
        var b = new Button { Text = text, Location = new Point(x, 250), Size = new Size(100, 34), FlatStyle = FlatStyle.Flat, BackColor = main ? Color.FromArgb(0x1D, 0xB9, 0x54) : Color.FromArgb(0x3A, 0x3A, 0x3A), ForeColor = main ? Color.Black : Color.White };
        b.FlatAppearance.BorderSize = 0; return b;
    }

    void Go()
    {
        if (_done) { try { Setup.Start(); } catch (Exception ex) { _text.Text = ex.Message; return; } Close(); return; }
        _busy = true; _go.Enabled = _close.Enabled = _one.Enabled = _two.Enabled = false; _bar.Visible = true; _web.Visible = false; if (_remove) _bar.Style = ProgressBarStyle.Marquee;
        bool one = _one.Checked, two = _two.Checked;
        var t = new Thread(() =>
        {
            string error = null;
            try { if (_remove) Setup.Uninstall(one); else Setup.Install(one, two, p => BeginInvoke((Action)(() => _bar.Value = p))); } catch (Exception ex) { error = ex.Message; }
            BeginInvoke((Action)(() => End(error)));
        });
        t.SetApartmentState(ApartmentState.STA); t.Start();
    }

    void End(string error)
    {
        _busy = false; _bar.Visible = false; _close.Enabled = true;
        if (error != null) { _text.Text = "That didn't work: " + error; _go.Enabled = _one.Enabled = _two.Enabled = true; _web.Visible = !_remove && !Setup.HasWebView(); return; }
        _one.Visible = _two.Visible = false; _close.Text = "Close"; _done = true;
        if (_remove) { _text.Text = "SMP is uninstalled."; _go.Visible = false; }
        else { _text.Text = "SMP is installed. You'll find it in the Start menu."; _go.Text = "Open it"; _go.Enabled = true; _web.Visible = !Setup.HasWebView(); }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SkinPlayer;

/// <summary>The privacy policy and the user agreement (PRIVACY.md and TERMS.md) and the licence, built into the program: links to them, and the window that shows them.</summary>
public static class Agreements
{
    public const string Privacy = "PRIVACY.md", Terms = "TERMS.md", Licence = "LICENSE.txt";
    static readonly Brush Blue = new SolidColorBrush(Color.FromRgb(0x4F, 0xA3, 0xE0));

    public static string Text(string name)
    {
        using var s = typeof(Agreements).Assembly.GetManifestResourceStream(name)!; using var r = new StreamReader(s); return r.ReadToEnd().Replace("\r", "");
    }

    /// <summary>A line of text in which {privacy}, {terms} and {licence} are links.</summary>
    public static TextBlock Line(string text, Brush color)
    {
        var t = new TextBlock { Foreground = color, TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var part in System.Text.RegularExpressions.Regex.Split(text, @"(\{privacy\}|\{terms\}|\{licence\})"))
            if (part is "{privacy}" or "{terms}" or "{licence}")
            {
                var (name, shown) = part == "{privacy}" ? (Privacy, "privacy policy") : part == "{terms}" ? (Terms, "terms") : (Licence, "GNU GPL version 3"); var l = new Hyperlink(new Run(shown)) { Foreground = Blue };
                l.Click += (_, _) => { var w = Make(name); w.Owner = Window.GetWindow(t); w.Topmost = w.Owner?.Topmost == true; w.Show(); }; t.Inlines.Add(l);
            }
            else t.Inlines.Add(new Run(part));
        return t;
    }

    internal static Window Make(string name)
    {
        var page = new StackPanel { Margin = new Thickness(28, 20, 28, 24), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Left };
        if (name == Licence) page.Children.Add(new TextBlock { Text = Text(name), FontFamily = new FontFamily("Consolas"), FontSize = 12 });
        else foreach (var line in Text(name).Split('\n').Where(l => l.Trim() != ""))
        {
            bool title = line.StartsWith("# "), head = line.StartsWith("## "), item = line.StartsWith("- ");
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = title ? 22 : head ? 15 : 13, FontWeight = title || head ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(item ? 14 : 0, head ? 12 : 3, 0, 5) };
            var bits = (item ? "•  " + line[2..] : line.TrimStart('#', ' ')).Split("**"); // every second bit is bold
            for (int i = 0; i < bits.Length; i++) t.Inlines.Add(new Run(bits[i].Replace("`", "")) { FontWeight = i % 2 == 1 ? FontWeights.SemiBold : t.FontWeight });
            page.Children.Add(t);
        }
        return new Window
        {
            Title = name == Privacy ? "SMP privacy policy" : name == Terms ? "SMP user agreement" : "GNU General Public License, version 3", Width = 760, Height = 700, MinWidth = 360, MinHeight = 300, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)), Foreground = Brushes.White, FontFamily = new FontFamily("Segoe UI"), Content = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        };
    }
}

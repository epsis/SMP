using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;

namespace SkinPlayer.Skins;

/// <summary>
/// The right-click menu in the skin's look: the same colours and font the Spotify browser window takes from the skin
/// (<see cref="SkinSession.Palette"/>). When the skin gives nothing, or its colours wouldn't read, the menu keeps the
/// usual Windows look.
/// </summary>
static class SkinMenu
{
    const string Xaml = """
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Style x:Key="Menu" TargetType="ContextMenu">
    <Setter Property="OverridesDefaultStyle" Value="True"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="ContextMenu">
      <Border Background="{DynamicResource MenuBg}" BorderBrush="{DynamicResource MenuLine}" BorderThickness="1" Padding="2" CornerRadius="3">
        <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
      </Border>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="Separator">
    <Setter Property="OverridesDefaultStyle" Value="True"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Separator">
      <Border Height="1" Margin="8,3" Background="{DynamicResource MenuLine}"/>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
  <Style TargetType="MenuItem">
    <Setter Property="OverridesDefaultStyle" Value="True"/>
    <Setter Property="Foreground" Value="{DynamicResource MenuFg}"/>
    <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="MenuItem">
      <Grid>
        <Border x:Name="Hi" Background="Transparent" CornerRadius="2" Padding="6,4,10,4" MinWidth="200">
          <Grid>
            <Grid.ColumnDefinitions><ColumnDefinition Width="22"/><ColumnDefinition Width="*"/><ColumnDefinition Width="18"/></Grid.ColumnDefinitions>
            <TextBlock x:Name="Check" Text="✓" Visibility="Collapsed" VerticalAlignment="Center"/>
            <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="True" VerticalAlignment="Center"/>
            <TextBlock x:Name="Arrow" Grid.Column="2" Text="›" FontSize="15" Visibility="Collapsed" VerticalAlignment="Center" HorizontalAlignment="Right"/>
          </Grid>
        </Border>
        <Popup x:Name="PART_Popup" Placement="Right" HorizontalOffset="-2" IsOpen="{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}" AllowsTransparency="True" Focusable="False" PopupAnimation="None">
          <Border Background="{DynamicResource MenuBg}" BorderBrush="{DynamicResource MenuLine}" BorderThickness="1" Padding="2" CornerRadius="3">
            <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
          </Border>
        </Popup>
      </Grid>
      <ControlTemplate.Triggers>
        <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Hi" Property="Background" Value="{DynamicResource MenuHi}"/><Setter Property="Foreground" Value="{DynamicResource MenuHiFg}"/></Trigger>
        <Trigger Property="IsChecked" Value="True"><Setter TargetName="Check" Property="Visibility" Value="Visible"/></Trigger>
        <Trigger Property="HasItems" Value="True"><Setter TargetName="Arrow" Property="Visibility" Value="Visible"/></Trigger>
        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.5"/></Trigger>
      </ControlTemplate.Triggers>
    </ControlTemplate></Setter.Value></Setter>
  </Style>
</ResourceDictionary>
""";
    static ResourceDictionary? _styles;
    static ResourceDictionary Styles => _styles ??= (ResourceDictionary)XamlReader.Parse(Xaml);

    /// <summary>"rgb(1, 2, 3)" / "rgba(1, 2, 3, 0.5)" → colour and opacity.</summary>
    static (Color c, double a)? Css(string? s)
    {
        var m = Regex.Matches(s ?? "", @"[\d.]+"); if (m.Count < 3) return null;
        double N(int i) => double.Parse(m[i].Value, System.Globalization.CultureInfo.InvariantCulture);
        return (Color.FromRgb((byte)Math.Clamp(N(0), 0, 255), (byte)Math.Clamp(N(1), 0, 255), (byte)Math.Clamp(N(2), 0, 255)), m.Count > 3 ? N(3) : 1);
    }
    static double Lum(Color c) { double F(byte v) { var x = v / 255.0; return x <= 0.03928 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); } return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B); }
    static double Contrast(Color a, Color b) { double x = Lum(a), y = Lum(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
    static Color Mix(Color a, Color b, double k) => Color.FromRgb((byte)(a.R * k + b.R * (1 - k)), (byte)(a.G * k + b.G * (1 - k)), (byte)(a.B * k + b.B * (1 - k)));
    static SolidColorBrush B(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>Dresses the menu (and its submenus) in the skin's look; false when it keeps the usual one.</summary>
    public static bool Apply(ContextMenu menu, string? palette)
    {
        if (palette == null) return false;
        try
        {
            using var doc = JsonDocument.Parse(palette); var p = doc.RootElement;
            string? S(string k) => p.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (Css(S("fg")) is not { } f) return false;
            var fg = f.c; Color bg;
            if (Css(S("bg")) is { a: >= 0.9 } b) bg = b.c;
            else bg = Lum(fg) > 0.4 ? Color.FromRgb(24, 25, 28) : Color.FromRgb(244, 244, 244); // the skin's text on a plain background it reads on
            if (Contrast(fg, bg) < 3) return false;
            var hi = Mix(fg, bg, 0.25); var hiFg = Contrast(fg, hi) >= 3 ? fg : Lum(bg) > 0.4 ? Colors.Black : Colors.White;
            menu.Resources.MergedDictionaries.Add(Styles);
            menu.Resources["MenuBg"] = B(bg); menu.Resources["MenuFg"] = B(fg); menu.Resources["MenuHi"] = B(hi); menu.Resources["MenuHiFg"] = B(hiFg); menu.Resources["MenuLine"] = B(Mix(fg, bg, 0.3));
            menu.Style = (Style)Styles["Menu"];
            var font = (S("font") ?? "").Split(',').Select(x => x.Trim().Trim('"', '\'')).FirstOrDefault(x => x.Length > 0 && !x.Contains("serif") && x != "monospace");
            if (font != null && Fonts.SystemFontFamilies.Any(ff => ff.Source.Equals(font, StringComparison.OrdinalIgnoreCase))) menu.FontFamily = new FontFamily(font);
            menu.FontSize = 13;
            return true;
        }
        catch (Exception ex) { Log.Write("skin menu look: " + ex.Message); return false; }
    }
}

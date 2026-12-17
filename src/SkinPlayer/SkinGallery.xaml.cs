

using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SkinPlayer.Skins;

namespace SkinPlayer;

/// <summary>Shows every skin of the chosen folders with a picture. Pictures are made in the background while it is shown. Lives in <see cref="Customise"/>.</summary>
public partial class SkinGallery : UserControl
{
    readonly SkinLibrary _library = SkinLibrary.Current;
    readonly string? _current;

    /// <summary>The user picked a skin.</summary>
    public event Action<string>? Chosen;

    public SkinGallery(string? current)
    {
        InitializeComponent();
        _current = current;
        Cards.ItemsSource = _library.Cards;
        _library.Changed += OnLibrary;
        _library.Urgency = c => c == Cards.SelectedItem ? 2 : InSight(c) ? 1 : 0;
        IsVisibleChanged += async (_, _) => { if (IsVisible && _started && HiddenSkins.TakeChanged()) await FillAsync(null, false); }; // one was brought back in Options
        Loaded += async (_, _) => { if (_started) return; _started = true; Search.Focus(); await FillAsync(); };
    }
    bool _started;

    /// <summary>The window closes: no more pictures in a hurry.</summary>
    public void Stop() { _library.Changed -= OnLibrary; _library.Urgency = null; _library.Hurry = false; }
    public void FocusSearch() => Search.Focus();

    /// <summary>Looks at the folders again and selects this skin, which makes its preview first.</summary>
    public Task ShowNewAsync(string path) => FillAsync(path);

    async Task FillAsync(string? want = null, bool clearSearch = true)
    {
        var keep = want ?? (Cards.SelectedItem as SkinCard)?.Path ?? _current;
        if (want != null && clearSearch && Search.Text != "") Search.Text = "";
        var filling = _library.RefreshAsync();
        _library.Hurry = true;
        for (int i = 0; i < 100 && _library.Cards.Count == 0 && !filling.IsCompleted; i++) await Task.Delay(20);
        Filter(); Select(keep);
        await filling;
        if (Cards.SelectedItem == null) Select(keep);
        ShowStatus();
    }

    void Select(string? path)
    {
        Cards.SelectedItem = _library.Cards.FirstOrDefault(c => c.Is(path)) ?? _library.Cards.FirstOrDefault();
        if (Cards.SelectedItem != null) Cards.ScrollIntoView(Cards.SelectedItem);
        ShowSelected();
    }

    void OnLibrary(SkinCard? c) { if (c != null) ShowSelected(c); ShowStatus(); }

    bool InSight(SkinCard c)
    {
        if (Cards.ItemContainerGenerator.ContainerFromItem(c) is not FrameworkElement { IsVisible: true } e || !Cards.IsAncestorOf(e)) return false;
        var y = e.TranslatePoint(new Point(0, 0), Cards).Y; return y + e.ActualHeight > 0 && y < Cards.ActualHeight;
    }

    void ShowStatus()
    {
        int left = _library.Left, shown = Cards.Items.Count;
        Status.Text = _library.Cards.Count == 0 ? "No skins yet. Add .wmz skins with \"Add…\", or add a folder with them under \"Folders\"." :
            _favouritesOnly && shown == 0 && Search.Text == "" ? "No favourites yet. Click the star on the skins you like." :
            (shown == _library.Cards.Count ? $"{shown} skins" : $"{shown} of {_library.Cards.Count} skins") + (left > 0 ? $" · improving previews, {left} to go (only needed once)" : "");
    }

    void ShowSelected(SkinCard? changed = null)
    {
        var c = Cards.SelectedItem as SkinCard; if (changed != null && changed != c) return;
        ApplyBtn.IsEnabled = RemoveBtn.IsEnabled = c != null; Big.Source = c == null ? null : c.Done && c.PictureFile != null ? SkinThumbs.Read(c.PictureFile) ?? c.Picture : c.Picture; BigName.Text = c?.Name ?? ""; BigNote.Text = c == null || c.Picture != null ? "" : c.Done ? c.Note : "Making a preview…";
    }

    async void Cards_Selected(object s, SelectionChangedEventArgs e)
    {
        ShowSelected(); ShowFavSide(); BigAuthor.Text = "";
        if (Cards.SelectedItem is not SkinCard c) return;
        var author = await Task.Run(() => { try { return Author(new SkinPackage(c.Path).Definition); } catch { return ""; } });
        if (Cards.SelectedItem == c) BigAuthor.Text = author;
    }

    static string Author(string wms)
    {
        var theme = Regex.Match(wms, @"<theme\b[^>]*>", RegexOptions.IgnoreCase).Value;
        var m = Regex.Match(theme, @"\bauthor\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
        var a = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value).Trim();
        return a == "" || a.StartsWith("res:", StringComparison.OrdinalIgnoreCase) ? "" : "By " + a;
    }

    void Filter()
    {
        var words = Search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Cards.Items.Filter = words.Length == 0 && !_favouritesOnly ? null : o => (!_favouritesOnly || ((SkinCard)o).Favourite) && words.All(w => ((SkinCard)o).Name.Contains(w, StringComparison.CurrentCultureIgnoreCase));
        ShowStatus();
    }

    void Search_Changed(object s, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        Filter();
        if (Cards.SelectedItem == null && Cards.Items.Count > 0) Cards.SelectedIndex = 0;
    }

    void Cards_DoubleClick(object s, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && ItemsControl.ContainerFromElement(Cards, (DependencyObject)e.OriginalSource) is ListBoxItem) Use();
    }
    void Apply_Click(object s, RoutedEventArgs e) => Use();
    void Use() { if (Cards.SelectedItem is SkinCard c) Chosen?.Invoke(c.Path); }
    /// <summary>For tests: selects a skin and uses it, as "Use this skin" does.</summary>
    internal void Cards_Pick(SkinCard c) { Cards.SelectedItem = c; Use(); }

    // ---- favourites: a star on each card and beside "Use this skin"; "★ Favourites" shows only those
    bool _favouritesOnly;
    void Star_Click(object s, RoutedEventArgs e) { e.Handled = true; if ((s as FrameworkElement)?.DataContext is SkinCard c) { c.Favourite = !c.Favourite; AfterStar(c); } }
    void FavSide_Click(object s, RoutedEventArgs e) { if (Cards.SelectedItem is SkinCard c) { c.Favourite = !c.Favourite; AfterStar(c); } }
    void AfterStar(SkinCard c) { ShowFavSide(); if (_favouritesOnly && !c.Favourite) Filter(); }
    void ShowFavSide() { var c = Cards.SelectedItem as SkinCard; FavSideBtn.IsEnabled = c != null; FavSideBtn.Content = c?.Favourite == true ? "★ Favourite" : "☆ Favourite"; }
    void Show_All(object s, RoutedEventArgs e) { _favouritesOnly = false; AllBtn.IsChecked = true; FavBtn.IsChecked = false; Filter(); }
    void Show_Favourites(object s, RoutedEventArgs e) { _favouritesOnly = true; AllBtn.IsChecked = false; FavBtn.IsChecked = true; Filter(); if (Cards.SelectedItem == null && Cards.Items.Count > 0) Cards.SelectedIndex = 0; }
    /// <summary>For tests.</summary>
    public void ShowFavourites(bool on) { if (on) Show_Favourites(this, new()); else Show_All(this, new()); }

    // ---- taking a skin out of the library: it is only hidden, and can come back (Undo here, or Options > Hidden skins)
    SkinCard? _removed;
    void Cards_RightDown(object s, MouseButtonEventArgs e) { if (ItemsControl.ContainerFromElement(Cards, (DependencyObject)e.OriginalSource) is ListBoxItem i) i.IsSelected = true; }
    void Cards_Key(object s, KeyEventArgs e) { if (e.Key == Key.Delete && Cards.SelectedItem is SkinCard c) { e.Handled = true; _ = RemoveAsync(c); } }
    void Cards_Menu(object s, ContextMenuEventArgs e)
    {
        if (Cards.SelectedItem is not SkinCard c || (e.CursorLeft >= 0 && ItemsControl.ContainerFromElement(Cards, (DependencyObject)e.OriginalSource) is not ListBoxItem)) { e.Handled = true; return; }
        var m = Cards.ContextMenu!.Items; m.Clear();
        void Item(string text, Action go) { var i = new MenuItem { Header = new TextBlock { Text = text, Foreground = Brushes.Black } }; i.Click += (_, _) => go(); m.Add(i); }
        Item("Use this skin", Use);
        Item(c.Favourite ? "Remove from favourites" : "Add to favourites", () => { c.Favourite = !c.Favourite; AfterStar(c); });
        Item("Show the file", () => System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{c.Path}\""));
        m.Add(new Separator()); Item("Remove from library", () => _ = RemoveAsync(c));
    }
    void Remove_Click(object s, RoutedEventArgs e) { if (Cards.SelectedItem is SkinCard c) _ = RemoveAsync(c); }
    /// <summary>SMP's own copy of a skin. Files in other folders are never touched.</summary>
    static string? OwnFile(SkinCard c) => c.Paths.FirstOrDefault(p => string.Equals(System.IO.Path.GetDirectoryName(p), Settings.AppSkins, StringComparison.OrdinalIgnoreCase) && File.Exists(p));
    internal async Task RemoveAsync(SkinCard c)
    {
        int at = Cards.Items.IndexOf(c); var next = at + 1 < Cards.Items.Count ? Cards.Items[at + 1] : at > 0 ? Cards.Items[at - 1] : null;
        HiddenSkins.Hide(c); _removed = c;
        RemovedText.Text = $"{c.Name} is out of the library. Options > Hidden skins brings it back."; RemovedUndo.Visibility = Visibility.Visible;
        RemovedDelete.Visibility = OwnFile(c) != null ? Visibility.Visible : Visibility.Collapsed; RemovedBar.Visibility = Visibility.Visible;
        await FillAsync((next as SkinCard)?.Path, false);
    }
    void Removed_Close(object s, RoutedEventArgs e) => RemovedBar.Visibility = Visibility.Collapsed;
    async void Removed_Undo(object s, RoutedEventArgs e) { if (_removed is not { } c) return; HiddenSkins.Show(c.Hash); RemovedBar.Visibility = Visibility.Collapsed; await FillAsync(c.Path, false); }
    async void Removed_Delete(object s, RoutedEventArgs e)
    {
        if (_removed is not { } c || OwnFile(c) is not { } file) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Log.Write($"skins: {file} moved to the Recycle Bin"); RemovedText.Text = $"{System.IO.Path.GetFileName(file)} is in the Recycle Bin."; RemovedUndo.Visibility = RemovedDelete.Visibility = Visibility.Collapsed;
            if (!c.Paths.Any(File.Exists)) HiddenSkins.Show(c.Hash); // no copy left anywhere: nothing to hide
        }
        catch (Exception ex) { Log.Write("deleting a skin: " + ex.Message); RemovedText.Text = "Couldn't delete the file: " + ex.Message; }
        await FillAsync(null, false);
    }

    void Folders_Click(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = FoldersBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var add = new MenuItem { Header = "Add a folder…" };
        add.Click += async (_, _) =>
        {
            var pick = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a folder with .wmz skins" };
            if (pick.ShowDialog(Window.GetWindow(this)) != true || Settings.Current.SkinFolders.Contains(pick.FolderName, StringComparer.OrdinalIgnoreCase)) return;
            Settings.Current.SkinFolders.Add(pick.FolderName); Settings.Current.Save(); await FillAsync();
        };
        menu.Items.Add(add); menu.Items.Add(new Separator());
        foreach (var f in Settings.Current.SkinFolders.ToList())
        {
            var stopShowing = new MenuItem { Header = "Stop showing this folder" };
            stopShowing.Click += async (_, _) => { Settings.Current.SkinFolders.Remove(f); Settings.Current.Save(); await FillAsync(); };
            var item = new MenuItem { Header = new TextBlock { Text = f, Foreground = Brushes.Black } }; item.Items.Add(stopShowing); menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}

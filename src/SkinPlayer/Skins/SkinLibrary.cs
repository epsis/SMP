using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Threading;

namespace SkinPlayer.Skins;

/// <summary>One skin. The same file in several folders (an older SMP's, say) is one skin: Path is the copy used, Paths are all of them.</summary>
public sealed class SkinCard(string hash, List<string> paths) : INotifyPropertyChanged
{
    public string Hash { get; } = hash;
    public string Path { get; } = paths[0];
    public List<string> Paths { get; } = paths;
    public bool Is(string? path) => path != null && Paths.Contains(path, StringComparer.OrdinalIgnoreCase);
    public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(paths[0]).Replace('_', ' ').Trim();
    internal string? PictureFile;
    internal bool Looked, Done, Busy;
    ImageSource? _picture; string _note = "…";
    public ImageSource? Picture { get => _picture; internal set { _picture = value; Note = value == null ? _note : ""; Tell(nameof(Picture)); } }
    public string Note { get => _note; internal set { _note = value; Tell(nameof(Note)); } }
    /// <summary>Starred in the Skins page (kept in the settings).</summary>
    public bool Favourite
    {
        get => Settings.Current.SkinFavourites.Any(p => p == Hash || Is(p));
        set { var f = Settings.Current.SkinFavourites; f.RemoveAll(p => p == Hash || Is(p)); if (value) f.Add(Hash); // by content, so the star stays when the file moves
            Settings.Current.Save(); Tell(nameof(Favourite)); Tell(nameof(Star)); }
    }
    public string Star => Favourite ? "★" : "☆";
    public event PropertyChangedEventHandler? PropertyChanged;
    void Tell(string p) => PropertyChanged?.Invoke(this, new(p));
}

/// <summary>
/// The skins of the chosen folders and their previews. Rough pictures appear at once; the real ones are made one by one in the
/// background, and several at a time while the gallery is open. UI thread only.
/// </summary>
public sealed class SkinLibrary
{
    public static SkinLibrary Current { get; } = new();

    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    int _running, _round;
    bool _hurry;

    public ObservableCollection<SkinCard> Cards { get; } = [];
    public event Action<SkinCard?>? Changed;
    /// <summary>Set by the gallery: which previews are wanted first.</summary>
    public Func<SkinCard, int>? Urgency;
    public int Left => Cards.Count(c => !c.Done);
    public bool Hurry { get => _hurry; set { _hurry = value; Pump(); } }

    public async Task RefreshAsync()
    {
        int round = ++_round;
        var folders = Settings.Current.SkinFolders.OrderBy(f => f.Equals(Settings.AppSkins, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ToList(); // the program's own copy of a skin is the one used
        var skins = await Task.Run(() => folders.SelectMany(f => { try { return Directory.EnumerateFiles(f, "*.wmz"); } catch { return []; } })
            .Distinct(StringComparer.OrdinalIgnoreCase).AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(f => (File: f, Hash: SkinThumbs.HashOf(f))).ToList()
            .GroupBy(x => x.Hash).Select(g => (g.Key, Files: g.Select(x => x.File).ToList()))
            .OrderBy(x => Path.GetFileName(x.Files[0]), StringComparer.CurrentCultureIgnoreCase).ToList());
        if (round != _round) return;
        skins.RemoveAll(x => HiddenSkins.Has(x.Key));
        if (!skins.Select(x => x.Key + "|" + string.Join("|", x.Files)).SequenceEqual(Cards.Select(c => c.Hash + "|" + string.Join("|", c.Paths)), StringComparer.OrdinalIgnoreCase))
        {
            var old = Cards.ToDictionary(c => c.Hash);
            Cards.Clear(); foreach (var (hash, files) in skins) Cards.Add(old.GetValueOrDefault(hash) is { } o && o.Paths.SequenceEqual(files, StringComparer.OrdinalIgnoreCase) ? o : new SkinCard(hash, files));
        }
        Changed?.Invoke(null);
        await Parallel.ForEachAsync(Cards.Where(c => !c.Looked).ToList(), new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (c, _) =>
        {
            string? file = null; ImageSource? picture = null; bool done = false;
            try
            {
                file = SkinThumbs.FileFor(c.Path); picture = SkinThumbs.Read(file, 300); done = picture != null || SkinThumbs.HasNone(file);
                if (picture == null) picture = QuickPicture.Make(new SkinPackage(c.Path));
            }
            catch (Exception ex) { Log.Write($"preview of {Path.GetFileName(c.Path)}: {ex.Message}"); done = file == null || done; }
            await _ui.InvokeAsync(() =>
            {
                c.Looked = true; c.PictureFile = file; c.Done = done; if (picture != null) c.Picture = picture; else if (done) c.Note = file == null ? "Can't be read" : "No preview";
                Changed?.Invoke(c);
            }, DispatcherPriority.Background);
        });
        SkinThumbs.SaveIndex();
        if (round == _round) Pump();
    }

    void Pump()
    {
        while (_running < (_hurry ? Math.Clamp(Environment.ProcessorCount / 2, 2, 4) : 1))
        {
            var c = Cards.Where(c => c.Looked && !c.Done && !c.Busy).OrderByDescending(c => Urgency?.Invoke(c) ?? 0).FirstOrDefault(); if (c == null) return;
            _ = MakeAsync(c);
        }
    }

    async Task MakeAsync(SkinCard c)
    {
        _running++; c.Busy = true;
        bool ok = await SkinThumbs.MakeAsync(c.Path, c.PictureFile!);
        if (ok && SkinThumbs.Read(c.PictureFile!, 300) is { } p) c.Picture = p; else if (c.Picture == null) c.Note = "No preview";
        c.Busy = false; c.Done = true; _running--;
        Changed?.Invoke(c);
        if (!_hurry) await Task.Delay(400); // leave some room for the skin in use
        Pump();
    }
}

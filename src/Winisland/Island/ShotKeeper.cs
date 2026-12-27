using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Winisland.Services;

namespace Winisland.Island;

/// <summary>A screenshot waiting in the island for a place to go.</summary>
internal sealed record HeldShot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    /// The file that gets dragged.
    public string Path { get; init; } = "";
    /// The copy Windows saved in Pictures\Screenshots, if there is one.
    public string? Original { get; init; }
    public Guid? Clip { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public DateTimeOffset Date { get; init; } = DateTimeOffset.Now;
}

/// <summary>
/// Holds each new screenshot until it is dragged somewhere. Once it lands there,
/// that is the only one left: the copies on this PC go away.
/// </summary>
internal sealed class ShotKeeper : IDisposable
{
    private static readonly string[] Snippers = { "SnippingTool", "ScreenClippingHost", "ScreenSketch", "ShareX", "Lightshot", "Greenshot", "Flameshot" };
    // The app it was dropped on may read the file late, for example when the message is sent.
    internal static readonly TimeSpan Grace = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Life = TimeSpan.FromHours(24);
    private const int Most = 12;

    private sealed record Doomed(string Path, DateTimeOffset When, bool Recycle);
    private sealed record Saved(List<HeldShot> Shots, List<Doomed> Doomed);

    private readonly string _folder;
    private readonly Dispatcher _ui;
    private readonly SettingsStore _settings;
    private readonly ClipStore _clips;
    private readonly DispatcherTimer _clean = new();
    private readonly Dictionary<Guid, BitmapSource> _thumbs = new();
    private FileSystemWatcher? _watcher;
    private List<HeldShot> _shots = new();
    private List<Doomed> _doomed = new();
    public IReadOnlyList<HeldShot> Shots => _shots;
    public event Action? Changed;
    public event Action<HeldShot>? Taken;

    public ShotKeeper(string folder, Dispatcher ui, SettingsStore settings, ClipStore clips, string? watch)
    {
        _folder = folder; _ui = ui; _settings = settings; _clips = clips;
        Load();
        _clean.Tick += (_, _) => Clean(DateTimeOffset.Now);
        if (watch is not null && Directory.Exists(watch))
        {
            try
            {
                _watcher = new FileSystemWatcher(watch) { NotifyFilter = NotifyFilters.FileName, InternalBufferSize = 4096 };
                _watcher.Created += (_, args) => OnFile(args.FullPath); _watcher.Renamed += (_, args) => OnFile(args.FullPath);
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException) { Log.Error("Watch the screenshots folder", ex); }
        }
        Clean(DateTimeOffset.Now);
    }

    private string ListPath => Path.Combine(_folder, "capturas.json");

    private void Load()
    {
        try
        {
            if (File.Exists(ListPath) && JsonSerializer.Deserialize<Saved>(File.ReadAllText(ListPath)) is { } saved)
            { _shots = saved.Shots.Where(shot => File.Exists(shot.Path)).ToList(); _doomed = saved.Doomed; }
            if (!Directory.Exists(_folder)) return;
            var known = _shots.Select(shot => shot.Path).Concat(_doomed.Select(doomed => doomed.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(_folder, "*.png")) if (!known.Contains(file)) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { Log.Error("Read held screenshots", ex); }
    }
    private void Save()
    {
        try
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(ListPath + ".tmp", JsonSerializer.Serialize(new Saved(_shots, _doomed))); File.Move(ListPath + ".tmp", ListPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Save held screenshots", ex); }
    }

    // One screenshot often arrives twice, as a file and through the clipboard, in either order.

    private HeldShot? Twin(int width, int height, Func<HeldShot, bool> missing) =>
        _shots.FirstOrDefault(shot => shot.Width == width && shot.Height == height && missing(shot) && DateTimeOffset.Now - shot.Date < TimeSpan.FromSeconds(12));

    public void OnCopied(ClipItem item)
    {
        if (item.Kind != ClipKind.Image || !_settings.Current.ShotsOn) return;
        if (Twin(item.Width, item.Height, shot => shot.Clip is null) is { } twin) { Replace(twin with { Clip = item.Id }); return; }
        if (!Snippers.Contains(item.AppName, StringComparer.OrdinalIgnoreCase)) return;
        if (_clips.ReadImage(item) is not { } png) return;
        try
        {
            Directory.CreateDirectory(_folder);
            var path = Path.Combine(_folder, $"Captura {item.Date.LocalDateTime:yyyy-MM-dd HH.mm.ss}.png");
            for (var i = 2; File.Exists(path); i++) path = Path.Combine(_folder, $"Captura {item.Date.LocalDateTime:yyyy-MM-dd HH.mm.ss} ({i}).png");
            File.WriteAllBytes(path, png);
            Hold(new HeldShot { Path = path, Clip = item.Id, Width = item.Width, Height = item.Height }, ClipStore.Decode(png, Math.Min(360, item.Width)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Hold a screenshot", ex); }
    }

    private void OnFile(string path)
    {
        if (!_settings.Current.ShotsOn || Path.GetExtension(path).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg")) return;
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(attempt == 0 ? 60 : 250);
                try
                {
                    var bytes = await File.ReadAllBytesAsync(path);
                    if (bytes.Length == 0) continue;
                    int width, height;
                    using (var stream = new MemoryStream(bytes)) { var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0]; width = frame.PixelWidth; height = frame.PixelHeight; }
                    var thumb = ClipStore.Decode(bytes, Math.Min(360, width));
                    _ = _ui.BeginInvoke(() =>
                    {
                        if (_shots.Any(shot => shot.Path == path || shot.Original == path)) return;
                        if (Twin(width, height, shot => shot.Original is null) is { } twin) Replace(twin with { Original = path });
                        else Hold(new HeldShot { Path = path, Original = path, Width = width, Height = height }, thumb);
                    });
                    return;
                }
                catch (FileNotFoundException) { return; }
                catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException) { if (attempt == 11) Log.Error("Read a screenshot", ex); }
            }
        });
    }

    private void Hold(HeldShot shot, BitmapSource thumb)
    {
        _thumbs[shot.Id] = thumb; _shots.Insert(0, shot);
        while (_shots.Count > Most) Forget(_shots[^1]);
        Save(); Changed?.Invoke(); Taken?.Invoke(shot); Plan();
    }
    private void Replace(HeldShot shot) { var at = _shots.FindIndex(old => old.Id == shot.Id); if (at >= 0) { _shots[at] = shot; Save(); Changed?.Invoke(); } }

    public BitmapSource? Thumb(HeldShot shot)
    {
        if (_thumbs.TryGetValue(shot.Id, out var thumb)) return thumb;
        try { return _thumbs[shot.Id] = ClipStore.Decode(File.ReadAllBytes(shot.Path), Math.Min(360, Math.Max(1, shot.Width))); }
        catch (Exception ex) when (ex is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException) { return null; }
    }

    public System.Windows.IDataObject? Pack(HeldShot shot)
    {
        if (!File.Exists(shot.Path)) { Forget(shot); Save(); Changed?.Invoke(); return null; }
        var data = new System.Windows.DataObject();
        var files = new System.Collections.Specialized.StringCollection { shot.Path }; data.SetFileDropList(files);
        // For editors that take a picture but not a file.
        try { data.SetImage(ClipStore.Decode(File.ReadAllBytes(shot.Path))); } catch (Exception ex) when (ex is IOException or NotSupportedException) { Log.Error("Read a held screenshot", ex); }
        return data;
    }

    /// <summary>After a drag: did it land? Explorer reports a move within a disk as "nothing happened", but the file is gone.</summary>
    public async void Dropped(HeldShot shot, System.Windows.DragDropEffects effect)
    {
        if (effect == System.Windows.DragDropEffects.None) { await Task.Delay(700); if (File.Exists(shot.Path)) return; }
        Deliver(shot, DateTimeOffset.Now);
    }

    internal void Deliver(HeldShot shot, DateTimeOffset now)
    {
        shot = _shots.FirstOrDefault(held => held.Id == shot.Id) ?? shot;
        _shots.RemoveAll(held => held.Id == shot.Id); _thumbs.Remove(shot.Id);
        var ours = IsOurs(shot.Path);
        if (_settings.Current.ShotDeleteOnDrop)
        {
            if (shot.Original is { } original) _doomed.Add(new(original, now + Grace, true));
            if (shot.Clip is { } clip && _clips.Items.FirstOrDefault(item => item.Id == clip) is { Pinned: false } item) _clips.Remove(item);
        }
        if (ours) _doomed.Add(new(shot.Path, now + Grace, false));
        Save(); Changed?.Invoke(); Plan();
    }

    /// Lets go of a screenshot without touching the copy Windows saved.
    public void Dismiss(HeldShot shot) { Forget(shot); Save(); Changed?.Invoke(); }
    private bool IsOurs(string path) => path.StartsWith(_folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private void Forget(HeldShot shot)
    {
        _shots.RemoveAll(held => held.Id == shot.Id); _thumbs.Remove(shot.Id);
        if (IsOurs(shot.Path)) try { File.Delete(shot.Path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _doomed.Add(new(shot.Path, DateTimeOffset.Now + Grace, false)); }
    }

    internal void Clean(DateTimeOffset now)
    {
        var changed = false;
        foreach (var old in _shots.Where(shot => now - shot.Date > Life).ToArray()) { Forget(old); changed = true; }
        foreach (var doomed in _doomed.Where(doomed => doomed.When <= now).ToArray())
        {
            _doomed.Remove(doomed); changed = true;
            if (!File.Exists(doomed.Path)) continue;
            try { if (doomed.Recycle) Recycle(doomed.Path); else File.Delete(doomed.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Remove a delivered screenshot", ex); _doomed.Add(doomed with { When = now + Grace }); }
        }
        if (changed) { Save(); Changed?.Invoke(); }
        Plan();
    }

    // Wakes only when something is due.
    private void Plan()
    {
        _clean.Stop();
        var due = _doomed.Select(doomed => doomed.When).Concat(_shots.Select(shot => shot.Date + Life)).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        if (due == DateTimeOffset.MaxValue) return;
        _clean.Interval = TimeSpan.FromSeconds(Math.Clamp((due - DateTimeOffset.Now).TotalSeconds + 1, 1, 86400)); _clean.Start();
    }

    /// The Recycle Bin, so a drop that went wrong can still be undone.
    private static void Recycle(string path)
    {
        RecentActions.Ours[path] = true;
        var operation = new FileOperation { Function = 3, From = path + "\0\0", Flags = 0x0040 | 0x0010 | 0x0004 | 0x0400 }; // undo, no questions, no window
        if (SHFileOperationW(ref operation) is var code and not 0) throw new IOException($"Recycle failed ({code})");
    }

    public static string? ScreenshotsFolder()
    {
        if (SHGetKnownFolderPath(new Guid("B7BEDE81-DF94-4682-A7D8-57A52620B86F"), 0, IntPtr.Zero, out var text) < 0) return null;
        try { return Marshal.PtrToStringUni(text); } finally { Marshal.FreeCoTaskMem(text); }
    }

    public void Dispose() { _watcher?.Dispose(); _clean.Stop(); }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation { public IntPtr Window; public uint Function; public string From; public string? To; public ushort Flags; public bool Aborted; public IntPtr Names; public string? Title; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperationW(ref FileOperation operation);
    [DllImport("shell32.dll")] private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);
}

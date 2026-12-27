using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Winisland.Services;

namespace Winisland.Island;

// The model follows Veylit's Clipboard.swift (MIT, Veylit contributors).
internal enum ClipKind { Text, Link, Color, Image, File }
internal enum ClipFilter { All, Text, Links, Images, Files, Colors, Pinned }

internal sealed record ClipItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public ClipKind Kind { get; init; }
    public string Text { get; init; } = "";
    public string[] Files { get; init; } = Array.Empty<string>();
    /// The encrypted picture beside the history, if this is an image.
    public string? ImageFile { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public long Bytes { get; init; }
    /// The program it was copied from.
    public string AppPath { get; init; } = "";
    public string AppName { get; init; } = "";
    public DateTimeOffset Date { get; init; } = DateTimeOffset.Now;
    public bool Pinned { get; init; }

    [System.Text.Json.Serialization.JsonIgnore] public string Label => Kind switch
    {
        ClipKind.Image => $"Imagen {Width}×{Height}",
        ClipKind.File => Files.Length == 1 ? Path.GetFileName(Files[0].TrimEnd('\\')) : $"{Files.Length} archivos: {string.Join(", ", Files.Take(3).Select(file => Path.GetFileName(file.TrimEnd('\\'))))}",
        ClipKind.Link when Uri.TryCreate(Text, UriKind.Absolute, out var uri) => (uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host) + (uri.AbsolutePath == "/" ? "" : Uri.UnescapeDataString(uri.AbsolutePath)),
        _ => FirstLine(Text)
    };
    private static string FirstLine(string text)
    {
        foreach (var line in text.AsSpan(0, Math.Min(text.Length, 2000)).EnumerateLines())
            if (!line.IsWhiteSpace()) return line.Trim().Slice(0, Math.Min(line.Trim().Length, 200)).ToString();
        return "";
    }
}

/// <summary>Works out what a piece of copied text is.</summary>
internal static partial class ClipSense
{
    [GeneratedRegex(@"^#(?:[0-9a-f]{3}|[0-9a-f]{6}|[0-9a-f]{8})$", RegexOptions.IgnoreCase)] private static partial Regex Hex();
    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*(?:,\s*[\d.]+\s*)?\)$", RegexOptions.IgnoreCase)] private static partial Regex Rgb();

    public static ClipKind Kind(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= 40 && Color(trimmed) is not null) return ClipKind.Color;
        return trimmed.Length < 4000 && !trimmed.Any(char.IsWhiteSpace) && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 ? ClipKind.Link : ClipKind.Text;
    }

    public static Color? Color(string text)
    {
        text = text.Trim();
        if (Hex().IsMatch(text))
        {
            var hex = text[1..]; if (hex.Length == 3) hex = string.Concat(hex.Select(c => $"{c}{c}"));
            byte At(int i) => byte.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber);
            return System.Windows.Media.Color.FromRgb(At(0), At(2), At(4));
        }
        var match = Rgb().Match(text);
        if (!match.Success) return null;
        var parts = new[] { 1, 2, 3 }.Select(i => int.Parse(match.Groups[i].Value)).ToArray();
        return parts.All(part => part <= 255) ? System.Windows.Media.Color.FromRgb((byte)parts[0], (byte)parts[1], (byte)parts[2]) : null;
    }

    /// Accents and capitals do not matter when searching.
    public static string Plain(string text)
    {
        var normal = text.Normalize(System.Text.NormalizationForm.FormD);
        var plain = new System.Text.StringBuilder(normal.Length);
        foreach (var c in normal) if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) plain.Append(char.ToLowerInvariant(c));
        return plain.ToString();
    }

    public static bool LooksLikeCode(string text) =>
        text.Contains('\n') && (text.Contains("  ") || text.Contains('\t')) && text.Count(c => c is '{' or '}' or ';' or '=' or '(' or '<') > text.Length / 60;
}

internal readonly record struct ClipLimits(TimeSpan Age, int Count, long ImageBytes);

/// <summary>
/// Everything copied, newest first. The list and every picture are encrypted
/// for this Windows user; only small thumbnails stay in memory.
/// </summary>
internal sealed class ClipStore : IDisposable
{
    private static readonly byte[] Purpose = "Winisland.Clipboard.v1"u8.ToArray();
    private const int ThumbSize = 96, ThumbLimit = 48;
    private readonly string _folder;
    private readonly Func<ClipLimits> _limits;
    private readonly Dictionary<Guid, BitmapSource> _thumbs = new();
    private readonly LinkedList<Guid> _thumbOrder = new();
    private readonly Timer _save;
    private readonly object _writing = new();
    private List<ClipItem> _items = new();
    private ClipItem? _deleted;
    private int _deletedAt;
    private volatile bool _dirty;
    public IReadOnlyList<ClipItem> Items => _items;
    public bool CanUndo => _deleted is not null;
    public event Action? Changed;

    public ClipStore(string folder, Func<ClipLimits> limits)
    {
        _folder = folder; _limits = limits;
        _save = new Timer(_ => Flush());
        Load(); Trim(DateTimeOffset.Now);
    }

    private string ListPath => Path.Combine(_folder, "history.dat");

    private void Load()
    {
        try
        {
            if (!File.Exists(ListPath)) return;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(ListPath), Purpose, DataProtectionScope.CurrentUser);
            _items = JsonSerializer.Deserialize<List<ClipItem>>(plain) ?? new();
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("Read clipboard history", ex);
            // Keep the unreadable file for a look, and start a new one.
            try { File.Move(ListPath, ListPath + ".unreadable", true); } catch (IOException) { }
        }
        // Pictures whose entry never got saved.
        try
        {
            if (!Directory.Exists(_folder)) return;
            var known = _items.Select(item => item.ImageFile).ToHashSet();
            foreach (var file in Directory.EnumerateFiles(_folder, "*.img")) if (!known.Contains(Path.GetFileName(file))) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Tidy clipboard pictures", ex); }
    }

    private void Touch() { _dirty = true; _save.Change(600, Timeout.Infinite); Changed?.Invoke(); }

    public void Flush()
    {
        lock (_writing)
        {
            if (!_dirty) return;
            _dirty = false;
            try
            {
                Directory.CreateDirectory(_folder);
                var sealedList = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(_items), Purpose, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(ListPath + ".tmp", sealedList); File.Move(ListPath + ".tmp", ListPath, true);
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { Log.Error("Save clipboard history", ex); }
        }
    }

    /// <summary>Encrypts a picture to disk. Safe to call off the UI thread.</summary>
    public string WriteImage(Guid id, byte[] png)
    {
        Directory.CreateDirectory(_folder);
        var name = id.ToString("N") + ".img";
        File.WriteAllBytes(Path.Combine(_folder, name), ProtectedData.Protect(png, Purpose, DataProtectionScope.CurrentUser));
        return name;
    }

    /// <summary>The full picture as PNG, read from disk each time.</summary>
    public byte[]? ReadImage(ClipItem item)
    {
        if (item.ImageFile is null) return null;
        try { return ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(_folder, item.ImageFile)), Purpose, DataProtectionScope.CurrentUser); }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { Log.Error("Read copied picture", ex); return null; }
    }

    public static BitmapSource Decode(byte[] png, int maximum = 0)
    {
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
        if (maximum > 0) image.DecodePixelWidth = maximum;
        image.EndInit(); image.Freeze();
        return image;
    }

    /// <summary>A small picture for lists. Null until it is ready, then the callback runs.</summary>
    public BitmapSource? Thumb(ClipItem item, Action<BitmapSource> ready)
    {
        if (_thumbs.TryGetValue(item.Id, out var hit)) { _thumbOrder.Remove(item.Id); _thumbOrder.AddLast(item.Id); return hit; }
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        _ = Task.Run(() =>
        {
            if (ReadImage(item) is not { } png) return;
            try
            {
                var thumb = Decode(png, Math.Min(ThumbSize, Math.Max(1, item.Width)));
                dispatcher.BeginInvoke(() => { Keep(item.Id, thumb); ready(thumb); });
            }
            catch (Exception ex) when (ex is NotSupportedException or FileFormatException or IOException) { Log.Error("Decode copied picture", ex); }
        });
        return null;
    }

    private void Keep(Guid id, BitmapSource thumb)
    {
        if (!_thumbs.TryAdd(id, thumb)) return;
        _thumbOrder.AddLast(id);
        while (_thumbOrder.Count > ThumbLimit) { _thumbs.Remove(_thumbOrder.First!.Value); _thumbOrder.RemoveFirst(); }
    }
    internal int ThumbCount => _thumbs.Count;

    public ClipItem Add(ClipItem item)
    {
        // Some apps announce the same picture several times over.
        if (item.Kind == ClipKind.Image && _items.FirstOrDefault() is { Kind: ClipKind.Image } last && (last.Width, last.Height, last.Bytes) == (item.Width, item.Height, item.Bytes)
            && ReadImage(item) is { } fresh && ReadImage(last) is { } before && fresh.AsSpan().SequenceEqual(before))
        {
            Forget(item); return last;
        }
        var same = item.Kind == ClipKind.Image ? -1 : _items.FindIndex(old => old.Kind == item.Kind && old.Text == item.Text && old.Files.SequenceEqual(item.Files));
        var next = new List<ClipItem>(_items);
        if (same >= 0) { item = item with { Id = next[same].Id, Pinned = next[same].Pinned }; next.RemoveAt(same); }
        next.Insert(0, item); _items = next;
        Trim(item.Date); Touch();
        return item;
    }

    /// Pinned items stay for ever. The rest go by age, by number and by the space their pictures take.
    internal void Trim(DateTimeOffset now)
    {
        var limits = _limits(); long bytes = 0; var others = 0; var kept = new List<ClipItem>(_items.Count);
        foreach (var item in _items)
        {
            var size = item.Kind == ClipKind.Image ? item.Bytes : 0;
            var keep = item.Pinned || now - item.Date <= limits.Age && others < limits.Count && bytes + size <= limits.ImageBytes;
            if (!keep) { Forget(item); continue; }
            kept.Add(item); if (!item.Pinned) { others++; bytes += size; }
        }
        if (kept.Count == _items.Count) return;
        _items = kept; Touch();
    }

    private void Forget(ClipItem item)
    {
        if (_thumbs.Remove(item.Id)) _thumbOrder.Remove(item.Id);
        if (item.ImageFile is null) return;
        try { File.Delete(Path.Combine(_folder, item.ImageFile)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("Delete copied picture", ex); }
    }

    public void TogglePin(ClipItem item) => Replace(item.Id, old => old with { Pinned = !old.Pinned });
    /// Used again: back to the top.
    public void Bump(ClipItem item)
    {
        var index = _items.FindIndex(old => old.Id == item.Id); if (index < 0) return;
        var next = new List<ClipItem>(_items); next.RemoveAt(index); next.Insert(0, item with { Date = DateTimeOffset.Now, Pinned = _items[index].Pinned }); _items = next; Touch();
    }
    private void Replace(Guid id, Func<ClipItem, ClipItem> change)
    {
        var index = _items.FindIndex(item => item.Id == id); if (index < 0) return;
        var next = new List<ClipItem>(_items); next[index] = change(next[index]); _items = next; Touch();
    }

    /// Gone for good, picture included.
    public void Remove(ClipItem item) { if (_items.All(old => old.Id != item.Id)) return; _items = _items.Where(old => old.Id != item.Id).ToList(); Forget(item); Touch(); }

    public void Delete(ClipItem item)
    {
        ForgetDeleted();
        _deletedAt = _items.FindIndex(old => old.Id == item.Id); if (_deletedAt < 0) return;
        _deleted = _items[_deletedAt];
        _items = _items.Where(old => old.Id != item.Id).ToList(); Touch();
    }
    public ClipItem? UndoDelete()
    {
        if (_deleted is not { } item) return null;
        _deleted = null;
        var next = new List<ClipItem>(_items); next.Insert(Math.Min(_deletedAt, next.Count), item); _items = next; Touch();
        return item;
    }
    /// The picture behind a deleted entry goes once it cannot be brought back.
    public void ForgetDeleted() { if (_deleted is { } item) { _deleted = null; Forget(item); } }

    public void Clear(bool keepPinned)
    {
        ForgetDeleted();
        foreach (var item in _items) if (!keepPinned || !item.Pinned) Forget(item);
        _items = keepPinned ? _items.Where(item => item.Pinned).ToList() : new(); Touch(); Flush();
    }

    public List<ClipItem> Find(string query, ClipFilter filter)
    {
        var words = ClipSense.Plain(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _items.Where(item => filter switch
        {
            ClipFilter.Text => item.Kind == ClipKind.Text, ClipFilter.Links => item.Kind == ClipKind.Link, ClipFilter.Images => item.Kind == ClipKind.Image,
            ClipFilter.Files => item.Kind == ClipKind.File, ClipFilter.Colors => item.Kind == ClipKind.Color, ClipFilter.Pinned => item.Pinned, _ => true
        }).Where(item =>
        {
            if (words.Length == 0) return true;
            var hay = ClipSense.Plain(item.Kind == ClipKind.File ? string.Join(' ', item.Files) + " " + item.AppName : item.Text + " " + item.Label + " " + item.AppName);
            return words.All(word => hay.Contains(word, StringComparison.Ordinal));
        }).OrderByDescending(item => item.Pinned).ToList();
    }

    public void Dispose() { ForgetDeleted(); _save.Dispose(); Flush(); }
}

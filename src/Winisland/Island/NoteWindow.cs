using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Winisland.Services;
using Forms = System.Windows.Forms;

namespace Winisland.Island;

internal sealed record NoteBook
{
    public List<string> Notes { get; init; } = new() { "" };
    public int Open { get; init; }
    public double? Left { get; init; }
    public double? Top { get; init; }
    public double Width { get; init; } = 340;
    public double Height { get; init; } = 300;
}

/// <summary>Keeps the notes on this computer only, encrypted for this Windows account.</summary>
internal sealed class NoteStore
{
    private readonly string _file;
    public NoteBook Book { get; private set; } = new();
    public NoteStore(string folder)
    {
        _file = Path.Combine(folder, "notas.bin");
        try { if (File.Exists(_file)) Book = Tidy(JsonSerializer.Deserialize<NoteBook>(WindowsCredentialProtection.Protect(File.ReadAllBytes(_file), false)) ?? new()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            // Unreadable is not the same as empty: keep it aside before anything is written over it.
            Log.Error("Read the notes", ex); try { File.Copy(_file, _file + ".ilegible", true); } catch (IOException) { }
        }
    }
    private static NoteBook Tidy(NoteBook book) { var notes = book.Notes is { Count: > 0 } ? book.Notes : new() { "" }; return book with { Notes = notes, Open = Math.Clamp(book.Open, 0, notes.Count - 1), Width = Math.Clamp(book.Width, 260, 1200), Height = Math.Clamp(book.Height, 180, 1200) }; }
    public void Save(NoteBook book)
    {
        if (book == Book) return;
        Book = Tidy(book);
        try { Directory.CreateDirectory(Path.GetDirectoryName(_file)!); File.WriteAllBytes(_file + ".tmp", WindowsCredentialProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(Book), true)); File.Move(_file + ".tmp", _file, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { Log.Error("Save the notes", ex); }
    }
}

/// <summary>The floating note: over every app, exactly where it was left. Esc puts it away. After Veylit's NoteWindow (MIT).</summary>
internal sealed class NoteWindow : Window
{
    private readonly NoteStore _store;
    private readonly List<string> _notes;
    private readonly TextBox _text;
    private readonly TextBlock _place = Glyphs.Label("", 11.5, FontWeights.Medium, Ink.Secondary, true), _hint = Glyphs.Label("Escribe algo", 14, FontWeights.Normal, Ink.Quaternary);
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly IslandButton _back, _next;
    private int _open;
    private bool _loading, _closing;

    public NoteWindow(NoteStore store)
    {
        _store = store; _notes = store.Book.Notes.ToList(); _open = store.Book.Open;
        Title = "Nota"; Width = store.Book.Width; Height = store.Book.Height; MinWidth = 260; MinHeight = 180; WindowStyle = WindowStyle.None; ShowInTaskbar = false; Topmost = true; WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Ink.Solid(Color.FromRgb(22, 22, 25)); Foreground = Ink.Primary; FontFamily = Fonts.Ui; UseLayoutRounding = true; TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 38, GlassFrameThickness = new Thickness(0, 0, 0, 1), ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false });
        SourceInitialized += (_, _) => { var handle = new WindowInteropHelper(this).Handle; int dark = 1, round = 2; DwmSetWindowAttribute(handle, 20, ref dark, 4); DwmSetWindowAttribute(handle, 33, ref round, 4); };

        IslandButton Icon(string glyph, string name, Action run) { var button = new IslandButton(ButtonLook.Icon, 26, 26, Glyphs.Icon(glyph, 11, Ink.Secondary), name) { ToolTip = name }; button.Click += (_, _) => { run(); _text!.Focus(); }; WindowChrome.SetIsHitTestVisibleInChrome(button, true); return button; }
        _back = Icon("", "Nota anterior", () => Go(_open - 1)); _next = Icon("", "Nota siguiente", () => Go(_open + 1));
        var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), Children = { _back, _place, _next } }; _place.Margin = new Thickness(4, 0, 4, 0);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 8, 0), Children = { Icon("", "Nota nueva (Ctrl+N)", New), Icon("", "Borrar esta nota", Erase), Icon(Glyphs.Close, "Guardar y ocultar (Esc)", Close2) } };
        _text = new TextBox
        {
            AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.Wrap, FontSize = 14, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Ink.Primary, CaretBrush = Ink.Primary,
            SelectionBrush = Ink.White(0.35), Padding = new Thickness(14, 2, 8, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FocusVisualStyle = null, UndoLimit = 200
        };
        _text.Resources = SettingsKit.Scroller(new Border()).Resources; System.Windows.Automation.AutomationProperties.SetName(_text, "Nota");
        _hint.VerticalAlignment = VerticalAlignment.Top; _hint.Margin = new Thickness(17, 2, 0, 0);
        _text.TextChanged += (_, _) => { _hint.Visibility = _text.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; if (_loading) return; _notes[_open] = _text.Text; _save.Stop(); _save.Start(); };
        var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) }); root.RowDefinitions.Add(new RowDefinition());
        root.Children.Add(left); root.Children.Add(right); Grid.SetRow(_hint, 1); Grid.SetRow(_text, 1); root.Children.Add(_hint); root.Children.Add(_text); Content = root;

        _save.Tick += (_, _) => Keep();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape) { Close2(); args.Handled = true; }
            else if (args.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control) { New(); args.Handled = true; }
        };
        LocationChanged += (_, _) => { if (IsVisible) { _save.Stop(); _save.Start(); } }; SizeChanged += (_, _) => { if (IsVisible) { _save.Stop(); _save.Start(); } };
        Closing += (_, args) => { if (!_closing) { args.Cancel = true; Close2(); } };
        Go(_open);
    }

    private void Go(int index)
    {
        _open = Math.Clamp(index, 0, _notes.Count - 1);
        _loading = true; _text.Text = _notes[_open]; _text.CaretIndex = _text.Text.Length; _text.IsUndoEnabled = false; _text.IsUndoEnabled = true; _loading = false;
        _place.Text = $"{_open + 1} de {_notes.Count}"; _back.IsEnabled = _open > 0; _next.IsEnabled = _open < _notes.Count - 1;
        _place.Visibility = _back.Visibility = _next.Visibility = _notes.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void New() { var blank = _notes.FindIndex(string.IsNullOrWhiteSpace); if (blank < 0) { _notes.Add(""); blank = _notes.Count - 1; } Go(blank); Keep(); }
    // Goes to the clipboard first, so a slip can be undone by pasting.
    private void Erase()
    {
        if (_notes[_open].Trim().Length > 0) try { Clipboard.SetText(_notes[_open]); } catch (COMException) { return; }
        _notes.RemoveAt(_open); if (_notes.Count == 0) _notes.Add(""); Go(Math.Min(_open, _notes.Count - 1)); Keep();
    }

    private void Keep() { _save.Stop(); _store.Save(new NoteBook { Notes = _notes.ToList(), Open = _open, Left = double.IsFinite(Left) ? Left : null, Top = double.IsFinite(Top) ? Top : null, Width = Width, Height = Height }); }

    /// Puts it away only when it is being typed in; otherwise brings it to the front.
    public void Toggle() { if (IsVisible && IsActive) Close2(); else Open(); }
    public void Open()
    {
        if (!IsVisible) Settle();
        Show(); Activate(); _text.Focus(); Keyboard.Focus(_text);
    }
    private void Settle()
    {
        var area = SystemParameters.WorkArea;
        Left = _store.Book.Left ?? area.Right - Width - 24; Top = _store.Book.Top ?? area.Top + 64;
        // A screen that is gone must not take the note with it.
        var all = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!all.Contains(new Point(Left + 40, Top + 20)) || !all.Contains(new Point(Left + Width - 40, Top + 20))) { Left = area.Right - Width - 24; Top = area.Top + 64; }
    }
    private void Close2() { Keep(); Hide(); }
    public void Shut() { Keep(); _closing = true; Close(); }
    internal void DebugType(string text) => _text.Text = text;
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

internal sealed partial class IslandFeatures
{
    private NoteWindow? _note;
    private void StartNotes() => _hotkeys.Add(settings => settings.HotkeyNote, ToggleNote);
    private void ToggleNote()
    {
        if (Private) { TellPrivate("Las notas están ocultas"); return; }
        (_note ??= new NoteWindow(new NoteStore(SettingsStore.DirectoryPath))).Toggle();
    }

    // Privacy

    public bool Private { get; private set; }
    private void StartPrivacy() { _hotkeys.Add(settings => settings.HotkeyPrivacy, () => SetPrivate(!Private)); _settings.Changed += OnPrivacySettings; OnPrivacySettings(null, EventArgs.Empty); }
    private void OnPrivacySettings(object? sender, EventArgs args) => _island.SetHiddenFromCapture(_settings.Current.HideFromCapture);
    private void SetPrivate(bool on)
    {
        Private = on;
        if (on) { _note?.Hide(); if (_board is { IsVisible: true }) _board.Hide(false); }
        _island.SetPrivate(on);
        _island.Announce(new Notice(Glyphs.Hide, Ink.WhiteColor(1), on ? "Modo privado activado" : "Modo privado desactivado", on ? "Títulos, notas y copias ocultos" : "Todo vuelve a verse", null, 2.6), always: true);
    }
    private void TellPrivate(string what) => _island.Announce(new Notice(Glyphs.Hide, Ink.WhiteColor(1), what, "Sal antes del modo privado", null, 2.6), always: true);

    private IEnumerable<UIElement> PrivacyPage()
    {
        var now = _settings.Current;
        yield return SettingsKit.Group("Modo privado",
            SettingsKit.Actions("Ocultar títulos, notas y copias", $"Para cuando alguien mira tu pantalla. Se activa y se quita con {Shortcut.Show(now.HotkeyPrivacy)}", IslandButton.Chip(Private ? "Desactivar" : "Activar", () => { SetPrivate(!Private); PageChanged?.Invoke("privacy"); })),
            SettingsKit.Toggle("No salir en capturas ni al compartir pantalla", "Tú ves la isla, pero los demás no. Tampoco saldrá en tus propias capturas.", now.HideFromCapture, on => Save(s => s with { HideFromCapture = on })));
    }

    internal string DebugNote(string what)
    {
        if (what == "privacy") { SetPrivate(!Private); return "ok"; }
        if (what.StartsWith("type ")) { _note?.DebugType(what[5..].Replace("\\n", "\n")); return "ok"; }
        ToggleNote(); return "ok";
    }
}

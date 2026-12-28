using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Winisland.Services;

namespace Winisland.Island;

internal sealed record ChatLine(string Text, DateTime At);

/// <summary>Everything one person, group or app has said lately. Kept in memory and nowhere else.</summary>
internal sealed class Conversation
{
    public required string Key { get; init; }
    public required string App { get; init; }
    public string Title { get; set; } = "";
    public bool Muted { get; set; }
    /// Counted in the list until the conversation is opened.
    public int Unread { get; set; }
    /// What the island still has to tell. Looking at the list is enough to clear it.
    public int News { get; set; }
    public ImageSource? Icon { get; set; }
    public string AppId { get; init; } = "";
    public List<ChatLine> Lines { get; set; } = new();
    public List<uint> Toasts { get; } = new();
    public DateTime At => Lines.Count == 0 ? DateTime.MinValue : Lines[^1].At;
}

internal enum Say { Now, Amend, Quiet, Digest }

/// <summary>
/// Decides when a message deserves to make the island grow. The first one does.
/// If the same chat goes on, it is only counted, and speaks again after a while
/// that gets longer each time. Many chats at once become a single summary.
/// </summary>
internal sealed class NoticeGate
{
    internal static readonly TimeSpan Rest = TimeSpan.FromMinutes(2), Longest = TimeSpan.FromMinutes(30), Calm = TimeSpan.FromMinutes(10), Window = TimeSpan.FromMinutes(1);
    internal const int Most = 3;
    private sealed class Memory { public DateTime Said, Heard; public TimeSpan Wait = Rest; }
    private readonly Dictionary<string, Memory> _chats = new();
    private readonly Queue<DateTime> _recent = new();
    private DateTime _digest;

    /// <param name="showing">The island is still showing this chat's last message.</param>
    public Say Decide(string chat, DateTime now, bool showing)
    {
        if (!_chats.TryGetValue(chat, out var memory)) _chats[chat] = memory = new Memory();
        var calm = now - memory.Heard >= Calm; memory.Heard = now; if (calm) memory.Wait = Rest;
        if (showing) return Say.Amend;
        if (!calm && now - memory.Said < memory.Wait) return Say.Quiet;
        while (_recent.Count > 0 && now - _recent.Peek() >= Window) _recent.Dequeue();
        if (_recent.Count >= Most)
        {
            if (now - _digest < Rest) return Say.Quiet;
            _digest = now; return Say.Digest;
        }
        if (!calm) memory.Wait = TimeSpan.FromMinutes(Math.Min(Longest.TotalMinutes, memory.Wait.TotalMinutes * 2.5));
        memory.Said = now; _recent.Enqueue(now); return Say.Now;
    }
    /// The person has read it: the next message is news again.
    public void Seen(string chat) => _chats.Remove(chat);
}

/// <summary>The notifications other apps send to Windows, read with its own listener.</summary>
internal sealed class ToastReader : IDisposable
{
    internal sealed record Toast(uint Id, string App, string AppId, string Title, string Body, DateTime At);
    private const string Switch = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _look = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly HashSet<uint> _known = new();
    private readonly RegistryWatch _watch;
    private bool _first = true, _busy, _on, _disposed;
    /// Turned off in Windows, so nothing can arrive.
    public bool WindowsOff { get; private set; }
    public bool Refused { get; private set; }
    public event Action<Toast>? Arrived;
    public event Action<IReadOnlyCollection<uint>>? Remaining;
    public event Action? Changed;

    public ToastReader(Dispatcher ui)
    {
        _ui = ui; _look.Tick += (_, _) => Look(); _watch = new RegistryWatch(Switch, ui, Check); WindowsOff = Off();
    }
    private static bool Off() { using var key = Registry.CurrentUser.OpenSubKey(Switch); return key?.GetValue("ToastEnabled") is 0; }
    private void Check() { var off = Off(); if (off == WindowsOff) return; WindowsOff = off; Apply(); Changed?.Invoke(); }
    public void Use(bool on) { if (_on == on) return; _on = on; Apply(); }

    private async void Apply()
    {
        // Its change event only works for packaged apps, so it is asked now and then, and never while Windows has them off.
        if (!_on || WindowsOff || _disposed) { _look.Stop(); return; }
        try
        {
            Refused = await UserNotificationListener.Current.RequestAccessAsync() != UserNotificationListenerAccessStatus.Allowed; Changed?.Invoke();
            if (Refused || _disposed || !_on || WindowsOff) return;
            _look.Start(); Look();
        }
        catch (COMException ex) { Refused = true; Log.Error("Ask to read notifications", ex); }
    }

    private async void Look()
    {
        if (_busy || _disposed) return; _busy = true;
        try
        {
            var all = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast); if (_disposed) return;
            foreach (var one in all.OrderBy(one => one.CreationTime))
            {
                if (!_known.Add(one.Id) || _first) continue;
                if (Read(one) is { } toast) Arrived?.Invoke(toast);
            }
            var here = all.Select(one => one.Id).ToHashSet(); if (_known.RemoveWhere(id => !here.Contains(id)) > 0) Remaining?.Invoke(here);
            _first = false;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { Log.Error("Read notifications", ex); _look.Stop(); }
        finally { _busy = false; }
    }
    private static Toast? Read(UserNotification one)
    {
        string app = "", id = ""; try { app = one.AppInfo.DisplayInfo.DisplayName; id = one.AppInfo.AppUserModelId; } catch (Exception ex) when (ex is COMException or NullReferenceException or InvalidCastException) { }
        var texts = one.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(text => text.Text).Where(text => !string.IsNullOrWhiteSpace(text)).ToArray() ?? Array.Empty<string>();
        return texts.Length == 0 ? null : new Toast(one.Id, app.Length > 0 ? app : "Aviso", id, texts[0].Trim(), string.Join("\n", texts.Skip(1)).Trim(), one.CreationTime.LocalDateTime);
    }
    public static void Clear(IEnumerable<uint> ids)
    {
        foreach (var id in ids) try { UserNotificationListener.Current.RemoveNotification(id); } catch (Exception ex) when (ex is COMException or ArgumentException) { }
    }
    public void Dispose() { _disposed = true; _look.Stop(); _watch.Dispose(); }
}

/// <summary>Joins notifications into conversations, newest first.</summary>
internal sealed class NoticeCenter : IDisposable
{
    private const int MostLines = 30, MostChats = 40;
    private readonly List<Conversation> _all = new();
    private readonly Func<IslandSettings> _settings;
    public ToastReader Toasts { get; }
    public IReadOnlyList<Conversation> All => _all;
    /// What has come since the list was last looked at, muted conversations aside.
    public int News => _all.Where(one => !one.Muted).Sum(one => one.News);
    public Presence Presence { get; }
    public event Action? Changed;
    public event Action<Conversation, ChatLine>? Arrived;

    public NoticeCenter(Dispatcher ui, Func<IslandSettings> settings)
    {
        _settings = settings; Presence = new Presence(ui, DateTime.Now); Toasts = new ToastReader(ui);
        Toasts.Arrived += OnToast; Toasts.Changed += () => Changed?.Invoke();
        // Read or cleared somewhere else.
        Toasts.Remaining += here => { foreach (var one in _all.Where(one => one.Toasts.Count > 0)) if (one.Toasts.RemoveAll(id => !here.Contains(id)) > 0 && one.Toasts.Count == 0) one.Unread = one.News = 0; Changed?.Invoke(); };
    }

    private bool IsMuted(string key) => _settings().ChatsMuted.Split('\n').Contains(key);
    /// <summary>The list has been looked at: nothing left to announce. The conversations keep their own count.</summary>
    public void SeeAll()
    {
        if (_all.All(one => one.News == 0)) return;
        foreach (var one in _all) one.News = 0; Changed?.Invoke();
    }

    internal async void OnToast(ToastReader.Toast toast)
    {
        // What came with the screen off is not news.
        if (!Presence.Here(toast.At)) return;
        var key = toast.App + "|" + toast.Title; var one = _all.FirstOrDefault(one => one.Key == key);
        if (one is null) _all.Add(one = new Conversation { Key = key, App = toast.App, AppId = toast.AppId, Title = toast.Title });
        one.Muted = IsMuted(key) || IsMuted(toast.App); one.Unread++; one.News++; one.Toasts.Add(toast.Id);
        var line = new ChatLine(toast.Body, toast.At); one.Lines.Add(line); if (one.Lines.Count > MostLines) one.Lines.RemoveAt(0);
        Tidy(); if (toast.AppId.Length > 0 && one.Icon is null) one.Icon = (await SourceApp.LoadAsync(toast.AppId)).Icon;
        Arrived?.Invoke(one, line);
    }
    private void Tidy()
    {
        _all.Sort((a, b) => b.At.CompareTo(a.At)); if (_all.Count > MostChats) _all.RemoveRange(MostChats, _all.Count - MostChats); Changed?.Invoke();
    }

    public void MarkRead(Conversation one)
    {
        if (one.Unread == 0) return;
        one.Unread = one.News = 0; ToastReader.Clear(one.Toasts); one.Toasts.Clear(); Changed?.Invoke();
    }
    public void Dismiss(Conversation one) { MarkRead(one); _all.Remove(one); Changed?.Invoke(); }
    public void Remute() { foreach (var one in _all) one.Muted = IsMuted(one.Key) || IsMuted(one.App); Changed?.Invoke(); }
    public void Dispose() { Presence.Dispose(); Toasts.Dispose(); }
}

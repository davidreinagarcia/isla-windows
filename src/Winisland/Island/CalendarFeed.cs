using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;
using Ical.Net.DataTypes;
using Microsoft.Win32;
using Winisland.Services;

namespace Winisland.Island;

internal sealed record Meeting(string Id, string Title, DateTime Start, DateTime End, bool AllDay, string Place, Uri? Join, int Calendar);

internal enum FeedState { None, Loading, Ready, Offline }

/// <summary>
/// The next days of one or more private .ics addresses, such as Google Calendar's
/// secret one. The address is a password: it is kept encrypted for this Windows
/// account, only ever sent to its own server, and never logged or shown again.
/// </summary>
internal sealed partial class CalendarFeed : IDisposable
{
    private const int MaximumBytes = 24 * 1024 * 1024;
    private readonly string _file;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMinutes(10) };
    private readonly DispatcherTimer _minute = new();
    private readonly Dictionary<string, (string Hash, DateTime Read, List<Meeting> Meetings)> _read = new();
    private List<string> _addresses;
    private HttpClient? _web;
    private bool _loading, _again, _disposed;
    public FeedState State { get; private set; }
    public int Count => _addresses.Count;
    public IReadOnlyList<Meeting> Meetings { get; private set; } = Array.Empty<Meeting>();
    public event Action? Changed;
    /// On every minute, for countdowns.
    public event Action? Minute;

    public CalendarFeed(string folder, Dispatcher ui)
    {
        _ui = ui; _file = Path.Combine(folder, "calendarios.bin"); _addresses = Load();
        _refresh.Tick += (_, _) => Refresh();
        _minute.Tick += (_, _) => { NextMinute(); Minute?.Invoke(); };
        SystemEvents.PowerModeChanged += OnPower;
        if (_addresses.Count > 0) Start();
    }

    private void Start() { State = FeedState.Loading; _refresh.Start(); NextMinute(); Refresh(); }
    private void NextMinute() { _minute.Stop(); _minute.Interval = TimeSpan.FromSeconds(60.2 - DateTime.Now.TimeOfDay.TotalSeconds % 60); _minute.Start(); }
    private void OnPower(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Resume) _ui.BeginInvoke(async () => { if (_disposed || _addresses.Count == 0) return; NextMinute(); Minute?.Invoke(); await Task.Delay(8000); Refresh(); });
    }

    // The addresses

    /// <summary>The address ready to use, or what is wrong with it.</summary>
    public static (Uri? Address, string Problem) Check(string text)
    {
        text = text.Trim();
        if (text.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text[9..];
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps) return (null, "Tiene que ser una dirección que empiece por https://");
        if (address.Host == "calendar.google.com" && !address.AbsolutePath.StartsWith("/calendar/ical/")) return (null, "Esa es la página del calendario. Hace falta la «Dirección secreta en formato iCal».");
        return (address, "");
    }
    /// Copied to be pasted here, so it must not linger in the clipboard history.
    public static bool IsSecret(string text) => text.Length < 2000 && SecretAddress().IsMatch(text);
    [GeneratedRegex(@"(https|webcal)://\S+(/private-[0-9a-f]+/\S*\.ics|\.ics\?\S*(token|key|auth))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex SecretAddress();

    /// <summary>Tries the address and keeps it if a calendar answers. Returns what went wrong, or nothing.</summary>
    public async Task<string> Add(string text)
    {
        var (address, problem) = Check(text);
        if (address is null) return problem;
        if (_addresses.Contains(address.AbsoluteUri)) return "Ese calendario ya está conectado.";
        try
        {
            var body = await Download(address.AbsoluteUri);
            if (!body.TrimStart('﻿', ' ', '\r', '\n').StartsWith("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)) return "Esa dirección no devuelve un calendario.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException) { return "No he podido leerlo. Comprueba la dirección y la conexión."; }
        _addresses.Add(address.AbsoluteUri); Save(); Start();
        return "";
    }

    public void Remove(int index)
    {
        if (index < 0 || index >= _addresses.Count) return;
        _read.Clear(); _addresses.RemoveAt(index); Save();
        if (_addresses.Count == 0) { _refresh.Stop(); _minute.Stop(); State = FeedState.None; Meetings = Array.Empty<Meeting>(); Changed?.Invoke(); }
        else Refresh();
    }
    public string HostOf(int index) => new Uri(_addresses[index]).Host is "calendar.google.com" ? "Google Calendar" : new Uri(_addresses[index]).Host;

    private List<string> Load()
    {
        try
        {
            if (File.Exists(_file)) return JsonSerializer.Deserialize<List<string>>(WindowsCredentialProtection.Protect(File.ReadAllBytes(_file), false)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { Log.Error("Read the calendar addresses", ex); }
        return new();
    }
    private void Save()
    {
        try
        {
            if (_addresses.Count == 0) { File.Delete(_file); return; }
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", WindowsCredentialProtection.Protect(JsonSerializer.SerializeToUtf8Bytes(_addresses), true)); File.Move(_file + ".tmp", _file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { Log.Error("Save the calendar addresses", ex); }
    }

    // Reading them

    private async Task<string> Download(string address)
    {
        _web ??= new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All, PooledConnectionLifetime = TimeSpan.FromMinutes(2), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(20) })
        { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = MaximumBytes };
        return Encoding.UTF8.GetString(await _web.GetByteArrayAsync(address));
    }

    public async void Refresh()
    {
        if (_disposed || _addresses.Count == 0) return;
        if (_loading) { _again = true; return; }
        _loading = true;
        var addresses = _addresses.ToArray(); var failed = false; var all = new List<Meeting>();
        for (var i = 0; i < addresses.Length; i++)
        {
            var address = addresses[i]; var index = i;
            _read.TryGetValue(address, out var before);
            try
            {
                var body = await Task.Run(() => Download(address));
                var next = await Task.Run(() =>
                {
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Stamps().Replace(body, "")))); var now = DateTime.Now;
                    // Same calendar and the same day: nothing new to work out.
                    return hash == before.Hash && before.Read.Date == now.Date ? before : (hash, now, Read(body, now, index, OwnerOf(address)));
                });
                if (_disposed) return;
                _read[address] = next;
            }
            // Never the exception itself: it can carry the address.
            catch (Exception ex) when (ex is not OutOfMemoryException) { failed = true; Log.Error("Refresh a calendar", new InvalidOperationException(ex.GetType().Name)); }
            if (_read.TryGetValue(address, out var have)) all.AddRange(have.Meetings.Select(meeting => meeting with { Calendar = index }));
        }
        _loading = false;
        if (_disposed) return;
        if (_again) { _again = false; Refresh(); return; }
        State = failed ? FeedState.Offline : FeedState.Ready;
        Meetings = all.DistinctBy(meeting => (meeting.Id, meeting.Start)).OrderBy(meeting => meeting.Start).ToList();
        Changed?.Invoke();
    }
    // Google stamps every download with the current time.
    [GeneratedRegex(@"^DTSTAMP:.*$", RegexOptions.Multiline)] private static partial Regex Stamps();
    private static string OwnerOf(string address)
    {
        var parts = new Uri(address).AbsolutePath.Split('/'); var at = Array.IndexOf(parts, "ical");
        return at >= 0 && at + 1 < parts.Length ? Uri.UnescapeDataString(parts[at + 1]) : "";
    }

    /// <summary>From yesterday to a week ahead, with repetitions, moved dates and time zones worked out.</summary>
    internal static List<Meeting> Read(string text, DateTime now, int index, string owner)
    {
        var calendar = Ical.Net.Calendar.Load(text); var found = new List<Meeting>();
        var from = now.Date.AddDays(-1); var to = now.Date.AddDays(8);
        foreach (var source in calendar.Events)
        {
            // Old events that never repeat are most of a calendar; skip them before the expensive part.
            if (source.Start is null || source.RecurrenceRules.Count == 0 && source.RecurrenceDates.Count == 0 && (source.Start.AsUtc > to.ToUniversalTime().AddDays(1) || (source.End ?? source.Start).AsUtc < from.ToUniversalTime().AddDays(-1))) continue;
            if (string.Equals(source.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;
            if (owner.Length > 0 && source.Attendees.Any(guest => guest.ParticipationStatus == "DECLINED" && guest.Value?.ToString().EndsWith(owner, StringComparison.OrdinalIgnoreCase) == true)) continue;
            foreach (var occurrence in source.GetOccurrences(new CalDateTime(from), new CalDateTime(to)))
            {
                var start = occurrence.Period.StartTime; var end = occurrence.Period.EndTime ?? start.Add(source.Duration);
                // A date has no time zone; an instant is shown in this computer's.
                var begins = source.IsAllDay ? start.Value.Date : start.AsUtc.ToLocalTime(); var ends = source.IsAllDay ? end.Value.Date : end.AsUtc.ToLocalTime();
                // One of the series that was moved or edited has its own entry.
                if (source.RecurrenceId is null && calendar.Events.Any(other => other.Uid == source.Uid && other.RecurrenceId is { } moved && moved.AsUtc == start.AsUtc)) continue;
                if (ends < now.Date) continue;
                found.Add(new Meeting(source.Uid ?? source.Summary ?? "", string.IsNullOrWhiteSpace(source.Summary) ? "Ocupado" : source.Summary.Trim(), begins, ends, source.IsAllDay, source.Location?.Trim() ?? "",
                    JoinLink(source.Properties.Where(p => p.Name is "X-GOOGLE-CONFERENCE" or "X-MICROSOFT-SKYPETEAMSMEETINGURL").Select(p => p.Value?.ToString()).Append(source.Url?.ToString()).Append(source.Location).Append(source.Description)), index));
            }
        }
        return found.OrderBy(meeting => meeting.Start).ToList();
    }

    private static readonly string[] Rooms = { "meet.google.com", "zoom.us", "teams.microsoft.com", "teams.live.com", "webex.com", "whereby.com", "meet.jit.si", "discord.gg", "gotomeeting.com" };
    /// The first link to a known video call. Anything else in an invitation is not worth a one-click button.
    internal static Uri? JoinLink(IEnumerable<string?> texts)
    {
        foreach (var text in texts)
            foreach (Match match in Links().Matches(text ?? ""))
                if (Uri.TryCreate(match.Value.TrimEnd('.', ',', ')', ';'), UriKind.Absolute, out var link) && Rooms.Any(room => link.Host == room || link.Host.EndsWith("." + room))) return link;
        return null;
    }
    [GeneratedRegex(@"https://[^\s<>""'\\]+", RegexOptions.IgnoreCase)] private static partial Regex Links();

    internal void Pretend(List<Meeting> meetings) { State = FeedState.Ready; Meetings = meetings; NextMinute(); Changed?.Invoke(); }

    public void Dispose() { _disposed = true; SystemEvents.PowerModeChanged -= OnPower; _refresh.Stop(); _minute.Stop(); _web?.Dispose(); }
}

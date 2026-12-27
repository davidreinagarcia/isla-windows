using System;
using System.IO;
using System.Text.Json;
using Winisland.Controls;

namespace Winisland.Services;

public sealed record IslandSettings
{
    public bool UseDynamicIsland { get; init; }
    public double NotchWidth { get; init; } = NotchMetrics.DefaultWidth;
    public double NotchHeight { get; init; } = NotchMetrics.DefaultHeight;
    public bool ExpandOnHover { get; init; } = true;
    public bool ShowLiveActivity { get; init; } = true;
    public bool HideInFullscreen { get; init; } = true;
    public bool ReducedMotion { get; init; }
    public bool ShowVolumeHud { get; init; } = true;
    public bool ShowNotifications { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public string MonitorDevice { get; init; } = "";
    public int FocusMinutes { get; init; } = 25;
    public int FocusDurationSeconds { get; init; }
    public bool HasLaunched { get; init; }
    public string IslandStyle { get; init; } = "Floating";
    public bool TrackPeek { get; init; } = true;
    public double GlassTint { get; init; } = 0.66;
    public string HotkeyIsland { get; init; } = "Win+Alt+I";
    public string HotkeyClipboard { get; init; } = "Win+Alt+V";
    public string HotkeyQueue { get; init; } = "Win+Alt+C";
    public string HiddenTabs { get; init; } = "";
    public bool OpenAtHome { get; init; }
    public bool SensorDots { get; init; } = true;
    public bool SensorNotices { get; init; } = true;
    public string HotkeyMic { get; init; } = "Win+Alt+S";
    public string HotkeyText { get; init; } = "Win+Alt+X";
    public string HotkeyRecord { get; init; } = "Win+Alt+O";
    public bool RecordSound { get; init; } = true;
    public bool RecordMic { get; init; }
    public int RecordFps { get; init; } = 30;
    public string RecordFolder { get; init; } = "";
    public bool NoticesOn { get; init; } = true;
    public string ChatsMuted { get; init; } = "";
    public bool NoticeText { get; init; } = true;
    public bool WeatherOn { get; init; } = true;
    public string WeatherCity { get; init; } = "Atlanta";
    public bool WeatherRain { get; init; } = true;
    public bool ShotsOn { get; init; } = true;
    public bool ShotDeleteOnDrop { get; init; } = true;
    public bool ShelfMoves { get; init; }
    public bool ClaudeNotices { get; init; } = true;
    public bool ClaudeAsks { get; init; } = true;
    public string ClaudeFolder { get; init; } = "";
    public string HotkeyNote { get; init; } = "Win+Alt+N";
    public string HotkeyPin { get; init; } = "Win+Alt+A";
    public string HotkeyUndo { get; init; } = "Win+Alt+Z";
    public bool UndoOn { get; init; } = true;
    public int UndoDays { get; init; } = 1;
    public bool DesktopsOn { get; init; } = true;
    public string HotkeyPrivacy { get; init; } = "Win+Alt+P";
    public bool HideFromCapture { get; init; }
    public bool DevicesOn { get; init; } = true;
    public string Pet { get; init; } = "";
    public bool MeetingPeek { get; init; } = true;
    public int MeetingLead { get; init; } = 5;
    public bool FocusAwake { get; init; } = true;
    public bool BrightnessHud { get; init; } = true;
    public bool BatteryHud { get; init; } = true;
    public bool ClipboardOn { get; init; } = true;
    public int ClipHours { get; init; } = 24;
    public int ClipMaxItems { get; init; } = 300;
    public int ClipMaxMb { get; init; } = 200;
    public string ClipExcluded { get; init; } = "1Password; Bitwarden; KeePass; KeePassXC; Dashlane; LastPass; ProtonPass; Enpass; NordPass";
}

public sealed class SettingsStore
{
    public static string DirectoryPath => Environment.GetEnvironmentVariable("WINISLAND_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Winisland");
    private static string FilePath => Path.Combine(DirectoryPath, "settings.json");
    public IslandSettings Current { get; private set; } = new();
    public event EventHandler? Changed;

    public SettingsStore()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = Normalize(JsonSerializer.Deserialize<IslandSettings>(File.ReadAllText(FilePath)) ?? new());
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            Log.Error("Load settings", ex);
        }
    }

    public void Update(IslandSettings settings)
    {
        var normalized = Normalize(settings);
        Directory.CreateDirectory(DirectoryPath);
        var temporary = FilePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(normalized, new JsonSerializerOptions { WriteIndented = true }));
        // Task and legacy Run registration roll back if the file cannot commit.
        using var startup = Current.StartWithWindows != normalized.StartWithWindows
            ? StartupRegistration.BeginChange(normalized.StartWithWindows) : null;
        try
        {
            startup?.Apply();
            File.Move(temporary, FilePath, true);
            startup?.Commit();
        }
        catch
        {
            throw;
        }
        Current = normalized;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static IslandSettings Normalize(IslandSettings settings) => settings with
    {
        NotchWidth = double.IsFinite(settings.NotchWidth) ? Math.Clamp(settings.NotchWidth, 160, 320) : NotchMetrics.DefaultWidth,
        NotchHeight = double.IsFinite(settings.NotchHeight) ? Math.Clamp(settings.NotchHeight, 24, 48) : NotchMetrics.DefaultHeight,
        FocusMinutes = Math.Clamp(settings.FocusMinutes, 1, 120),
        MonitorDevice = settings.MonitorDevice ?? "",
        GlassTint = double.IsFinite(settings.GlassTint) ? Math.Clamp(settings.GlassTint, 0.35, 1) : 0.66,
        HotkeyIsland = settings.HotkeyIsland ?? "", HotkeyClipboard = settings.HotkeyClipboard ?? "", HotkeyQueue = settings.HotkeyQueue ?? "", HotkeyNote = settings.HotkeyNote ?? "", HotkeyPrivacy = settings.HotkeyPrivacy ?? "", HotkeyUndo = settings.HotkeyUndo ?? "", HotkeyPin = settings.HotkeyPin ?? "", UndoDays = settings.UndoDays == 7 ? 7 : 1, HiddenTabs = settings.HiddenTabs ?? "", ClaudeFolder = settings.ClaudeFolder ?? "", ClipExcluded = settings.ClipExcluded ?? "",
        Pet = settings.Pet is "Cat" or "Dog" or "Wolf" or "Parrot" or "Bunny" or "Penguin" ? settings.Pet : "",
        HotkeyMic = settings.HotkeyMic ?? "", HotkeyText = settings.HotkeyText ?? "", HotkeyRecord = settings.HotkeyRecord ?? "",
        ChatsMuted = settings.ChatsMuted ?? "", RecordFolder = settings.RecordFolder ?? "", WeatherCity = settings.WeatherCity ?? "", RecordFps = settings.RecordFps == 60 ? 60 : 30,
        MeetingLead = Math.Clamp(settings.MeetingLead, 1, 30),
        ClipHours = Math.Clamp(settings.ClipHours, 1, 24 * 365), ClipMaxItems = Math.Clamp(settings.ClipMaxItems, 10, 2000), ClipMaxMb = Math.Clamp(settings.ClipMaxMb, 10, 5000),
        IslandStyle = settings.IslandStyle is "Notch" or "Glass" ? settings.IslandStyle : "Floating",
        FocusDurationSeconds = settings.FocusDurationSeconds > 0
            ? Math.Clamp(settings.FocusDurationSeconds, 1, 86400)
            : Math.Clamp(settings.FocusMinutes, 1, 120) * 60
    };

}

using System;
using System.IO;
using System.IO.Pipes;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Winisland.Island;

/// <summary>
/// Drives the island for screenshots and measurements without touching the real
/// pointer. Exists only when started with --island-debug, for this user only.
/// </summary>
internal static class IslandDebug
{
    public const string Pipe = "Winisland.IslandDebug";

    public static async void Listen(IslandWindow island, Dispatcher dispatcher)
    {
        while (!dispatcher.HasShutdownStarted)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, leaveOpen: true); using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                while (await reader.ReadLineAsync() is { } line) await writer.WriteLineAsync(await Try(island, line.Trim()));
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) { await Task.Delay(100); }
        }
    }

    private static async Task<string> Try(IslandWindow island, string line)
    {
        try { return await Run(island, line); } catch (Exception ex) when (ex is ArgumentException or FormatException or IndexOutOfRangeException or InvalidOperationException) { return "error " + ex.Message; }
    }

    private static async Task<string> Run(IslandWindow island, string line)
    {
        var words = line.Split(' ');
        switch (words[0])
        {
            case "expand": island.Expand(true); break;
            case "collapse": island.Collapse(); break;
            case "peek": island.ShowPeek(words.Length > 1 ? double.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture) : 3.2); break;
            case "tab": island.Select(Enum.Parse<IslandTab>(words[1], true)); break;
            case "style": island.DebugStyle(words[1]); break;
            case "hover": island.DebugHover(words[1] == "on"); break;
            case "outputs": island.DebugOutputs(words[1] == "on"); break;
            case "welcome": ((App)System.Windows.Application.Current).ShowWelcome(); break;
            case "settings": ((App)System.Windows.Application.Current).DebugSettings(words[1]); break;
            case "tray": ((App)System.Windows.Application.Current).DebugTrayStyle(words[1]); break;
            case "clip": return ((App)System.Windows.Application.Current).Features.DebugClip(line.Length > 5 ? line[5..] : "");
            case "shelf": return ((App)System.Windows.Application.Current).Features.DebugShelf(line.Length > 6 ? line[6..] : "");
            case "claude": return ((App)System.Windows.Application.Current).Features.DebugClaude(line.Length > 7 ? line[7..] : "");
            case "today": return ((App)System.Windows.Application.Current).Features.DebugToday(line.Length > 6 ? line[6..] : "");
            case "focus": return ((App)System.Windows.Application.Current).Features.DebugFocus(line.Length > 6 ? line[6..] : "");
            case "signal": return ((App)System.Windows.Application.Current).Features.DebugSignal(line.Length > 7 ? line[7..] : "");
            case "note": return ((App)System.Windows.Application.Current).Features.DebugNote(line.Length > 5 ? line[5..] : "");
            case "devices": return ((App)System.Windows.Application.Current).Features.DebugDevices(line.Length > 8 ? line[8..] : "");
            case "recent": return ((App)System.Windows.Application.Current).Features.DebugRecent(line.Length > 7 ? line[7..] : "");
            case "desktops": return ((App)System.Windows.Application.Current).Features.DebugDesktops(line.Length > 9 ? line[9..] : "");
            case "pin": return ((App)System.Windows.Application.Current).Features.DebugPin(line.Length > 4 ? line[4..] : "");
            case "tools": return ((App)System.Windows.Application.Current).Features.DebugTools(line.Length > 6 ? line[6..] : "");
            case "notices": return ((App)System.Windows.Application.Current).Features.DebugNotices(line.Length > 8 ? line[8..] : "");
            case "spotify": return ((App)System.Windows.Application.Current).Features.DebugSpotify(line.Length > 8 ? line[8..] : "");
            case "weather": return ((App)System.Windows.Application.Current).Features.DebugWeather(line.Length > 8 ? line[8..] : "");
            case "pet": return ((App)System.Windows.Application.Current).Features.DebugPet(words[1]);
            case "media": return island.Media.Trace;
            case "wait": await Task.Delay(int.Parse(words[1])); break;
            case "resetframes": FrameClock.WorstGap = 0; break;
            case "state": return $"mode={island.Model.Mode} kind={island.Model.Kind} pinned={island.Model.Pinned} size={island.Model.Size} hovering={island.Model.Hovering} running={FrameClock.Running} frames={FrameClock.Frames} worst={FrameClock.WorstGap * 1000:0.0}ms app={island.Media.AppName} title={island.Media.Track.Title}";
            case "quit": System.Windows.Application.Current.Shutdown(); break;
            default: return "?";
        }
        return "ok";
    }
}

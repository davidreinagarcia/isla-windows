using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;

namespace Winisland.Services;

/// <summary>Coming and going: closing on request, leaving nothing behind, and the link that brings someone new.</summary>
internal static class Installation
{
    private const string QuitName = @"Local\Winisland.Quit", RunningName = @"Local\Winisland.Desktop";

    // Sharing. The link comes from Isla.props, so every version of the island shares itself.
    public static string ShareUrl { get; } = typeof(Installation).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(one => one.Key == "ShareUrl")?.Value ?? "";
    public static string Name { get; } = typeof(Installation).Assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product is { Length: > 0 } name ? name : "Isla";
    public static string Invitation(string url) =>
        $"Prueba Isla, una isla dinámica para Windows: música, portapapeles, capturas, agenda y más, arriba de la pantalla. Es gratis.\n\nSe descarga aquí: {url}\n\nLa primera vez, Windows dirá que no la conoce. Pulsa «Más información» y luego «Ejecutar de todas formas».";
    public static string WhatsAppLink(string text) => "https://wa.me/?text=" + Uri.EscapeDataString(text);
    public static string MailLink(string text) => "mailto:?subject=" + Uri.EscapeDataString("Una isla dinámica para Windows") + "&body=" + Uri.EscapeDataString(text.Replace("\n", "\r\n"));

    // Closing. The installer, the uninstaller and "isla.cmd" ask this way, so nothing is cut short.
    public static EventWaitHandle QuitSignal() => new(false, EventResetMode.AutoReset, QuitName);
    /// <summary>Asks the running island to close and waits for it. True once none is running.</summary>
    public static bool Quit()
    {
        if (EventWaitHandle.TryOpenExisting(QuitName, out var signal)) using (signal) signal.Set();
        for (var i = 0; i < 50; i++)
        {
            if (!Mutex.TryOpenExisting(RunningName, out var running)) return true;
            running.Dispose(); Thread.Sleep(200);
        }
        return false;
    }

    // Leaving
    /// <summary>The uninstaller beside this copy, or null when it was never installed.</summary>
    public static string? Uninstaller => Path.Combine(AppContext.BaseDirectory, "unins000.exe") is var path && File.Exists(path) ? path : null;
    /// <summary>Hands over to the uninstaller, which closes the island, shows its progress and says goodbye.</summary>
    public static void Uninstall(bool forget)
    {
        using var process = Process.Start(new ProcessStartInfo(Uninstaller ?? throw new InvalidOperationException("Not installed."), "/SILENT /BORRARDATOS=" + (forget ? "1" : "0")) { UseShellExecute = false });
    }

    /// <summary>Run by the uninstaller: takes out everything the island put outside its own folder.</summary>
    public static int CleanUp(bool forget)
    {
        var clean = StartupRegistration.Configure("remove-owned") == 0;
        void Try(string what, Action step)
        {
            try { step(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or JsonException or InvalidOperationException) { Log.Error(what, ex); clean = false; }
        }
        Try("Unregister browser companion", () => BrowserIntegration.Unregister(Environment.ProcessPath!));
        Try("Disconnect Claude Code", Island.ClaudeService.Unplug);
        if (forget) Try("Delete the saved data", () => Forget(SettingsStore.DirectoryPath));
        return clean ? 0 : 1;
    }

    /// <summary>Deletes the data folder. Only ever a folder that is recognisably the island's.</summary>
    internal static void Forget(string folder)
    {
        if (!Directory.Exists(folder)) return;
        if (!File.Exists(Path.Combine(folder, "settings.json"))) throw new InvalidOperationException("Not an island data folder: " + folder);
        for (var attempt = 0; ; attempt++)
            try { Directory.Delete(folder, true); return; }
            catch (Exception ex) when (attempt < 10 && (ex is IOException or UnauthorizedAccessException)) { Thread.Sleep(300); }
    }
}

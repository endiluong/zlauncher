using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace ZLauncher;

/// <summary>
/// Controls the ZHome widgets (Local LLM, Services). ZHome watches %APPDATA%\ZHome\settings.json, so changing the file is enough;
/// it runs without admin and ends by itself when both widgets are off.
/// </summary>
static class ZHomeControl
{
    public static readonly string ExePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\ZHome\ZHome.exe");
    static readonly string SettingsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"ZHome\settings.json");
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsInstalled => File.Exists(ExePath);

    public static bool IsRunning
    {
        get
        {
            var found = Process.GetProcessesByName("ZHome");
            foreach (var p in found) p.Dispose();
            return found.Length > 0;
        }
    }

    public static bool Get(string key, bool fallback) =>
        Read()?[key] is JsonValue v && v.TryGetValue(out bool b) ? b : fallback;

    /// <summary>Switches one widget on or off, and starts ZHome when needed.</summary>
    public static bool Show(string key, bool on)
    {
        // Not running means nothing is on screen: turning one widget on must not bring the other one back too.
        bool running = IsRunning;
        bool ok = Update(s =>
        {
            if (!running && on) { s["ShowLlm"] = false; s["ShowServices"] = false; } // a JSON node can have only one parent
            s[key] = on;
        });
        return ok && (!on || running || Start());
    }

    public static bool Set(string key, bool value) => Update(s => s[key] = value);

    public static bool Start()
    {
        try { Process.Start(new ProcessStartInfo(ExePath) { UseShellExecute = true })?.Dispose(); return true; }
        catch (Win32Exception) { return false; }
    }

    public static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("ZHome") is string; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue("ZHome", $"\"{ExePath}\""); else k.DeleteValue("ZHome", throwOnMissingValue: false);
        }
    }

    static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>An empty object when there is no file yet; null when it can't be read (half-edited), so it is never overwritten.</summary>
    static JsonObject? Read()
    {
        if (!File.Exists(SettingsPath)) return new JsonObject();
        for (int attempt = 0; ; attempt++)
        {
            try { return JsonNode.Parse(File.ReadAllText(SettingsPath), null, Lenient) as JsonObject; }
            catch (IOException) when (attempt < 4) { Thread.Sleep(50); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return null; }
        }
    }

    static bool Update(Action<JsonObject> change)
    {
        if (Read() is not { } s) return false;
        change(s);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, s.ToJsonString(Indented));
            File.Move(tmp, SettingsPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}

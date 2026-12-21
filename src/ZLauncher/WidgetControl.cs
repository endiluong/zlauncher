using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace ZLauncher;

/// <summary>
/// Controls one of the small widgets (ZClaude, ZGame) through its settings.json and the window message "(name).Command".
/// They need no admin, so "off" simply quits the widget and autostart is a plain Run entry.
/// </summary>
sealed class WidgetControl(string name)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const int CmdReload = 1, CmdQuit = 2;

    readonly string _exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", name, name + ".exe");
    readonly string _settings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), name, "settings.json");
    readonly int _message = RegisterWindowMessage(name + ".Command");

    public bool IsInstalled => File.Exists(_exe);
    public bool IsRunning => Process.GetProcessesByName(name).Length > 0;

    public JsonObject Read()
    {
        try { return JsonNode.Parse(File.ReadAllText(_settings)) as JsonObject ?? new JsonObject(); }
        catch { return new JsonObject(); }
    }

    /// <summary>Read-modify-write settings.json, then ask the running widget to apply it.</summary>
    public void Update(string key, bool value)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                var s = Read();
                s[key] = value;
                Directory.CreateDirectory(Path.GetDirectoryName(_settings)!);
                File.WriteAllText(_settings, s.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                break;
            }
            catch (IOException) { Thread.Sleep(50); } // the widget may be saving at the same moment
        }
        Post(CmdReload);
    }

    public bool Start()
    {
        try { using var _ = Process.Start(new ProcessStartInfo(_exe) { UseShellExecute = true }); return true; }
        catch (Win32Exception) { return false; }
    }

    public void Quit() => Post(CmdQuit);

    public bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(name) != null; }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(name, $"\"{_exe}\""); else k.DeleteValue(name, false);
        }
    }

    void Post(int command)
    {
        var hwnd = FindWindow(null, name);
        if (hwnd != IntPtr.Zero) PostMessage(hwnd, _message, new IntPtr(command), IntPtr.Zero);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string message);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
}

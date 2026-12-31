using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ZGame;

/// <summary>One app as the user knows it: every process that runs from the same install folder.</summary>
sealed record RunningApp(string Key, string Name, long Bytes, IReadOnlyList<int> Pids);

/// <summary>How to start an app again after Game Mode.</summary>
sealed record ClosedApp(string Key, string Name, string Path, string Arguments, string? AppId);

/// <summary>
/// Lists, closes and reopens the user's own apps. Windows itself, drivers, game launchers, games, VPNs, WSL and
/// developer tools are never listed, and neither is anything in another session or running as admin.
/// </summary>
static class AppCloser
{
    // Folder names (any path segment) that are never offered.
    static readonly HashSet<string> ProtectedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "ZLauncher", "ZMonitor", "ZClaude", "ZGame", "Claude-Data",
        "Temp", "WSL", "Tailscale", "Cloudflare", "Git", "nodejs", "nvm", "nvm4w", "dotnet", "Python", "EdgeWebView", "Common Files", "Windows Defender",
        "AMD", "NVIDIA Corporation", "Intel", "Realtek", "Topping", "Microsoft GameInput", "XboxService", "Packages", "GearUPBooster", "iGameCenter", "Flydigi Space Station", "MSI Afterburner",
        "Steam", "Epic Games", "Battle.net", "Riot Games", "EA Desktop", "Ubisoft Game Launcher", "GOG Galaxy", "Rockstar Games",
    };

    // Store packages that games or Windows rely on.
    static readonly string[] ProtectedPackages =
        ["Microsoft.Gaming", "Microsoft.Xbox", "MicrosoftWindows.", "Microsoft.Windows.", "Microsoft.WindowsTerminal", "Microsoft.VCLibs", "AdvancedMicroDevices", "NVIDIACorp", "RealtekSemiconductor"];

    static readonly string[] GameFolders =
        [@"\steamapps\common\", @"\XboxGames\", @"\Riot Games\", @"\GOG Games\", @"\EA Games\", @"\Ubisoft Game Launcher\games\"];

    static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\";

    /// <summary>Background apps that hold no work of the user's: ticked the first time Game Mode runs.</summary>
    public static bool IsSafeDefault(string key) =>
        Path.GetFileName(key).ToLowerInvariant() is "wallpaper_engine" or "ollama";

    public static List<RunningApp> List() =>
        Scan().GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RunningApp(g.Key, NameOf(g.ToList()), g.Sum(p => p.Bytes), g.Select(p => p.Pid).ToList()))
            .OrderByDescending(a => a.Bytes).ToList();

    /// <summary>
    /// Asks the app's windows to close. Once no window is left, its remaining background processes are ended.
    /// Returns null, with the app still running, when a window stays open (usually "save changes?").
    /// </summary>
    public static ClosedApp? Close(string key, TimeSpan patience)
    {
        var members = Scan().Where(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (members.Count == 0) return null;

        var windows = VisibleWindows(members.Select(p => p.Pid).ToHashSet());
        // The process to start again: the one with a window, else the first that started.
        var main = members.Where(p => windows.Any(w => w.Pid == p.Pid)).OrderBy(p => p.Started).FirstOrDefault()
            ?? members.OrderBy(p => p.Started).First();
        var closed = new ClosedApp(key, NameOf(members), main.Path, RestartArguments(main, windows.Count > 0), AppIdOf(main.Pid));

        foreach (var w in windows) PostMessage(w.Handle, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
        var deadline = DateTime.UtcNow + patience;
        while (VisibleWindows(PidsOf(key)).Count > 0)
        {
            if (DateTime.UtcNow > deadline) return null;
            Thread.Sleep(150);
        }
        if (windows.Count > 0) WaitForExit(key, TimeSpan.FromSeconds(3)); // let it finish saving by itself

        foreach (var p in Scan().Where(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
        {
            try { using var process = Process.GetProcessById(p.Pid); process.Kill(); }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { }
        }
        return WaitForExit(key, TimeSpan.FromSeconds(3)) ? closed : null;
    }

    /// <summary>Starts the app again unless it is already back. Throws when it can't be started.</summary>
    public static void Reopen(ClosedApp app)
    {
        if (PidsOf(app.Key).Count > 0) return;
        var start = app.AppId != null
            ? new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + app.AppId)
            : new ProcessStartInfo(app.Path, app.Arguments) { WorkingDirectory = Path.GetDirectoryName(app.Path) ?? "" };
        start.UseShellExecute = true;
        using var _ = Process.Start(start);
    }

    // ---------- processes ----------

    sealed record Proc(int Pid, string Path, string Key, long Bytes, DateTime Started);

    static List<Proc> Scan()
    {
        int session = Process.GetCurrentProcess().SessionId;
        var list = new List<Proc>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                try
                {
                    if (p.SessionId != session || p.Id == Environment.ProcessId) continue;
                    var h = OpenProcess(0x1001 /* TERMINATE | QUERY_LIMITED_INFORMATION */, false, p.Id);
                    if (h == IntPtr.Zero) continue; // elevated or protected
                    string path;
                    try { path = ImagePath(h); } finally { CloseHandle(h); }
                    if (KeyFor(path) is { } key) list.Add(new Proc(p.Id, path, key, p.WorkingSet64, p.StartTime));
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { } // it just exited
            }
        return list;
    }

    static HashSet<int> PidsOf(string key) =>
        Scan().Where(p => p.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Select(p => p.Pid).ToHashSet();

    static bool WaitForExit(string key, TimeSpan time)
    {
        var deadline = DateTime.UtcNow + time;
        while (PidsOf(key).Count > 0)
        {
            if (DateTime.UtcNow > deadline) return false;
            Thread.Sleep(150);
        }
        return true;
    }

    /// <summary>The app's install folder (or Store package name), or null when the process must not be offered.</summary>
    public static string? KeyFor(string path)
    {
        if (path.Length == 0 || path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = path.Split('\\');
        if (parts.Take(parts.Length - 1).Any(ProtectedFolders.Contains)) // "Steam" also covers its games
            return null;

        bool wallpaper = path.Contains(@"\wallpaper_engine\", StringComparison.OrdinalIgnoreCase);
        if (!wallpaper && GameFolders.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase))) return null;

        int store = Array.FindIndex(parts, s => s.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase));
        if (store >= 0 && store + 1 < parts.Length - 1)
        {
            string package = parts[store + 1].Split('_')[0];
            return ProtectedPackages.Any(p => package.StartsWith(p, StringComparison.OrdinalIgnoreCase)) ? null : package;
        }

        // First folder below the usual install roots; vendors with many products need one level more.
        foreach (string root in InstallRoots)
        {
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            var below = path[root.Length..].Split('\\');
            if (below.Length < 2) break;
            int depth = below.Length > 2 && below[0].ToLowerInvariant() is "google" or "microsoft" or "adobe" or "mozilla" or "jetbrains" ? 2 : 1;
            return root + string.Join('\\', below.Take(Math.Min(depth, below.Length - 1)));
        }
        return Path.GetDirectoryName(path);
    }

    // Most specific first.
    static readonly string[] InstallRoots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        }.Where(r => r.Length > 0).Select(r => r + @"\").ToArray();

    static string NameOf(List<Proc> members)
    {
        string name = ProductNameOf(members);
        // Not a real name, only the exe's ("DecodeProcess", "wallpaper64") or a placeholder: the folder says more.
        bool bare = name.StartsWith("TODO", StringComparison.OrdinalIgnoreCase)
            || members.Any(m => name.Equals(Path.GetFileNameWithoutExtension(m.Path), StringComparison.OrdinalIgnoreCase));
        if (!bare) return name;
        string key = members[0].Key;
        return (key.Contains('\\') ? Path.GetFileName(key) : key[(key.LastIndexOf('.') + 1)..]).Replace('_', ' ');
    }

    static string ProductNameOf(List<Proc> members)
    {
        var main = members.OrderByDescending(p => p.Bytes).First();
        try
        {
            var info = FileVersionInfo.GetVersionInfo(main.Path);
            string? name = members.Select(m => m.Path).Distinct().Count() > 1 ? info.ProductName ?? info.FileDescription : info.FileDescription;
            if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
        }
        catch { }
        return Path.GetFileNameWithoutExtension(main.Path);
    }

    static string RestartArguments(Proc p, bool hadWindow)
    {
        string args = ArgumentsOf(p.Pid);
        if (hadWindow && Path.GetFileName(p.Path).ToLowerInvariant() is "chrome.exe" or "msedge.exe" or "brave.exe")
            args = (args.Replace("--no-startup-window", "") + " --restore-last-session").Trim(); // bring the tabs back
        return args;
    }

    static string ImagePath(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        int len = sb.Capacity;
        return QueryFullProcessImageName(h, 0, sb, ref len) ? sb.ToString() : "";
    }

    static string ArgumentsOf(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        IntPtr buffer = IntPtr.Zero;
        try
        {
            NtQueryInformationProcess(h, 60 /* ProcessCommandLineInformation */, IntPtr.Zero, 0, out int size);
            if (size <= 16) return "";
            buffer = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(h, 60, buffer, size, out _) != 0) return "";
            // UNICODE_STRING: length in bytes, then (at 8) the text pointer.
            string line = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 8), (ushort)Marshal.ReadInt16(buffer) / 2);
            return WithoutProgram(line);
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseHandle(h);
        }
    }

    /// <summary>Drops the program from a command line: the quoted part, or everything up to the first space.</summary>
    public static string WithoutProgram(string line)
    {
        line = line.TrimStart();
        int end = line.StartsWith('"') ? line.IndexOf('"', 1) + 1 : line.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase) is >= 0 and var i ? i + 4 : line.IndexOf(' ');
        return end <= 0 ? "" : line[end..].Trim();
    }

    static string? AppIdOf(int pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var id = new StringBuilder(256);
            int len = id.Capacity;
            return GetApplicationUserModelId(h, ref len, id) == 0 && id.ToString().Contains('!') ? id.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // ---------- windows ----------

    static List<(IntPtr Handle, int Pid)> VisibleWindows(HashSet<int> pids)
    {
        var list = new List<(IntPtr, int)>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out int pid);
            if (!pids.Contains(pid) || !IsWindowVisible(h) || GetWindowTextLength(h) == 0) return true;
            if ((GetWindowLong(h, -20) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            // Suspended Store apps keep an invisible ("cloaked") window.
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked == 2) return true;
            list.Add((h, pid));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetApplicationUserModelId(IntPtr h, ref int size, StringBuilder id);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(IntPtr h, int cls, IntPtr buffer, int size, out int needed);
}

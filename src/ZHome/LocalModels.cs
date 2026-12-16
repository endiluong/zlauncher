using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace ZHome;

/// <summary>Starts, stops and finds local models: Strata (one server process per model) and Ollama (models loaded by its service).</summary>
static class LocalModels
{
    const string Ollama = "http://127.0.0.1:11434";
    static readonly string StrataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Strata\terminal\current");
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    static readonly HttpClient SlowHttp = new() { Timeout = TimeSpan.FromMinutes(5) };
    static Process? _starting; // a Strata server that may not listen yet

    /// <summary>The listed model that is running now, and whether it already answers.</summary>
    public static async Task<(ModelEntry? Model, bool Ready)> FindRunningAsync(IReadOnlyList<ModelEntry> models, string preferred)
    {
        foreach (var m in models.Where(m => m.IsStrata).OrderByDescending(m => m.Name == preferred))
            if (Endpoint(m) is { } ep && ListenerPid(ep.Port) != 0)
                return (m, await AnswersAsync(ep));
        if (models.Any(m => !m.IsStrata))
        {
            var loaded = await OllamaLoadedAsync() ?? [];
            if (models.Where(m => !m.IsStrata).OrderByDescending(m => m.Name == preferred).FirstOrDefault(m => loaded.Contains(m.Model)) is { } hit)
                return (hit, true);
        }
        return (null, false);
    }

    /// <summary>Loads the model. Returns null when it is ready, otherwise what went wrong.</summary>
    public static async Task<string?> StartAsync(ModelEntry model, CancellationToken ct)
    {
        if (!model.IsStrata) return await LoadOllamaAsync(model, ct);

        if (Endpoint(model) is not { } ep) return "Can't read " + Path.GetFileName(model.Profile);
        if (ListenerPid(ep.Port) == 0)
        {
            string python = Path.Combine(StrataDir, @"python\python.exe");
            if (!File.Exists(python)) return "Strata isn't installed";
            var info = new ProcessStartInfo(python) { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = StrataDir };
            foreach (var a in new[] { Path.Combine(StrataDir, "strata.py"), "serve", "--profile", FullProfile(model), "--offline", "--quiet" }) info.ArgumentList.Add(a);
            info.Environment["PYTHONUTF8"] = "1";
            _starting = Process.Start(info);
        }
        for (var t = Stopwatch.StartNew(); t.Elapsed < TimeSpan.FromMinutes(4); await Task.Delay(1000, ct))
        {
            if (await AnswersAsync(ep)) return null;
            if (_starting is { HasExited: true }) { _starting = null; return "It stopped while loading"; }
        }
        return "It took too long to load";
    }

    /// <summary>Stops every listed model except <paramref name="keep"/>. Returns null, or why one is still running.</summary>
    public static async Task<string?> StopOthersAsync(IReadOnlyList<ModelEntry> models, ModelEntry? keep)
    {
        if (_starting is { HasExited: false } p && keep?.IsStrata != true) Kill(p);
        _starting = null;
        foreach (var m in models.Where(m => m != keep && m.IsStrata))
        {
            if (Endpoint(m) is not { } ep) continue;
            if (keep is { IsStrata: true } && Endpoint(keep)?.Port == ep.Port && keep.Name == Running) continue;
            int pid = ListenerPid(ep.Port);
            if (pid == 0) continue;
            try
            {
                using var owner = Process.GetProcessById(pid);
                if (!owner.ProcessName.StartsWith("python", StringComparison.OrdinalIgnoreCase)) return $"Port {ep.Port} is used by {owner.ProcessName}";
                if (!Kill(owner)) return "Close its window: it was started as administrator";
            }
            catch (ArgumentException) { } // already gone
            for (int i = 0; i < 40 && ListenerPid(ep.Port) != 0; i++) await Task.Delay(250);
            if (ListenerPid(ep.Port) != 0) return "It didn't stop";
        }
        var loaded = models.Any(m => !m.IsStrata) ? await OllamaLoadedAsync() ?? [] : [];
        foreach (var m in models.Where(m => m != keep && !m.IsStrata && loaded.Contains(m.Model)))
            try { (await SlowHttp.PostAsJsonAsync(Ollama + "/api/generate", new { model = m.Model, keep_alive = 0 })).Dispose(); }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return "Ollama didn't answer"; }
        return null;
    }

    /// <summary>
    /// The model this widget last saw ready. Two Strata configs can share one port, and the server doesn't say
    /// which one it runs without its key, so a switch between them restarts it unless this matches.
    /// </summary>
    public static string Running { get; set; } = "";

    static bool Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); return true; }
        catch (InvalidOperationException) { return true; }
        catch (Exception ex) when (ex is Win32Exception or AggregateException) { App.Log("Stop model: " + ex.Message); return p.HasExitedSafe(); }
    }

    static bool HasExitedSafe(this Process p) { try { return p.HasExited; } catch { return false; } }

    static string FullProfile(ModelEntry m) => Environment.ExpandEnvironmentVariables(m.Profile);

    /// <summary>Host and port from the Strata config. The key in the same file is never read into a variable or logged.</summary>
    static (string Host, int Port)? Endpoint(ModelEntry m)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(FullProfile(m)));
            string host = doc.RootElement.TryGetProperty("host", out var h) ? h.GetString() ?? "" : "";
            int port = doc.RootElement.TryGetProperty("port", out var p) ? p.GetInt32() : 0;
            return port == 0 ? null : (host is "" or "0.0.0.0" ? "127.0.0.1" : host, port);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>Any HTTP answer (401 without the key) means the server is up.</summary>
    static async Task<bool> AnswersAsync((string Host, int Port) ep)
    {
        try { using var r = await Http.GetAsync($"http://{ep.Host}:{ep.Port}/status", HttpCompletionOption.ResponseHeadersRead); return true; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    static async Task<HashSet<string>?> OllamaLoadedAsync()
    {
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Ollama + "/api/ps"));
            return doc.RootElement.GetProperty("models").EnumerateArray().Select(m => m.GetProperty("name").GetString() ?? "").ToHashSet();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { return null; }
    }

    static async Task<string?> LoadOllamaAsync(ModelEntry model, CancellationToken ct)
    {
        if (await OllamaLoadedAsync() == null)
        {
            string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Ollama\ollama app.exe");
            if (!File.Exists(app)) return "Ollama isn't installed";
            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true })?.Dispose();
            for (int i = 0; i < 20 && await OllamaLoadedAsync() == null; i++) await Task.Delay(1000, ct);
        }
        try
        {
            // An empty prompt only loads the model; -1 keeps it loaded until the switch goes off.
            using var r = await SlowHttp.PostAsJsonAsync(Ollama + "/api/generate", new { model = model.Model, keep_alive = -1 }, ct);
            return r.IsSuccessStatusCode ? null : r.StatusCode == System.Net.HttpStatusCode.NotFound ? "Ollama doesn't have this model" : "Ollama couldn't load it";
        }
        catch (HttpRequestException) { return "Ollama didn't answer"; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return "It took too long to load"; }
    }

    // ---------- which process listens on a port ----------

    [StructLayout(LayoutKind.Sequential)]
    struct TcpRow { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort, Pid; }

    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);

    static int ListenerPid(int port)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2 /* IPv4 */, 3 /* listeners */, 0);
        size += 1024; // room for rows added in between
        IntPtr buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, 2, 3, 0) != 0) return 0;
            int count = Marshal.ReadInt32(buffer), row = Marshal.SizeOf<TcpRow>();
            for (int i = 0; i < count; i++)
            {
                var r = Marshal.PtrToStructure<TcpRow>(buffer + 4 + i * row);
                if ((((r.LocalPort & 0xFF) << 8) | ((r.LocalPort >> 8) & 0xFF)) == port) return (int)r.Pid;
            }
            return 0;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}

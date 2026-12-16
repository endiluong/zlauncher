using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;

namespace ZHome;

/// <summary>Checks one service and remembers since when it is down.</summary>
sealed class ServiceCheck(ServiceEntry entry)
{
    public ServiceEntry Entry => entry;
    /// <summary>Null until the first answer.</summary>
    public bool? Up { get; private set; }
    public string Detail { get; private set; } = "...";

    static readonly HttpClient Http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
    { Timeout = TimeSpan.FromSeconds(8) };

    int _failures;
    DateTime _downSince;
    long _next;

    bool IsSsh => entry.Type.Equals("Ssh", StringComparison.OrdinalIgnoreCase);

    /// <summary>Runs the check when it is due: every 30 s, SSH every 60 s, and 5 s after a first failure.</summary>
    public async Task RunIfDueAsync()
    {
        if (Environment.TickCount64 < _next) return;
        _next = long.MaxValue;
        string? detail = null;
        try { detail = await CheckAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or OperationCanceledException or UriFormatException
                                     or InvalidOperationException or System.ComponentModel.Win32Exception) { }

        if (detail != null) { _failures = 0; Up = true; Detail = detail; }
        else
        {
            if (_failures++ == 0) _downSince = DateTime.Now;
            // One missed answer is often just the network waking up: ask again before turning red.
            if (_failures >= 2) { Up = false; Detail = "down " + Ago(DateTime.Now - _downSince); }
        }
        _next = Environment.TickCount64 + (_failures == 1 ? 5_000 : IsSsh ? 60_000 : 30_000);
    }

    /// <summary>Text to show when up, or null when down.</summary>
    async Task<string?> CheckAsync()
    {
        var clock = Stopwatch.StartNew();
        switch (entry.Type.ToLowerInvariant())
        {
            case "http":
                using (var r = await Http.GetAsync(entry.Target, HttpCompletionOption.ResponseHeadersRead))
                    return (int)r.StatusCode < 500 ? $"{clock.ElapsedMilliseconds} ms" : null;
            case "tcp":
                int colon = entry.Target.LastIndexOf(':');
                if (colon < 1 || !int.TryParse(entry.Target[(colon + 1)..], out int port)) return null;
                using (var tcp = new TcpClient())
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                {
                    await tcp.ConnectAsync(entry.Target[..colon], port, cts.Token);
                    return $"{clock.ElapsedMilliseconds} ms";
                }
            case "ssh":
                return await SshAsync();
            default:
                return null;
        }
    }

    async Task<string?> SshAsync()
    {
        if (entry.Target.Length == 0 || entry.Target.StartsWith('-')) return null;
        var info = new ProcessStartInfo("ssh.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-n", "-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=5", entry.Target, entry.Command }) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            var err = p.StandardError.ReadToEndAsync(cts.Token);
            string text = (await p.StandardOutput.ReadToEndAsync(cts.Token)).Trim();
            await err;
            await p.WaitForExitAsync(cts.Token);
            if (p.ExitCode != 0) return null;
            string line = text.Split('\n')[0].Trim();
            return line.Length == 0 ? "up" : line.Length > 18 ? line[..18] : line;
        }
        catch (OperationCanceledException) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
    }

    static string Ago(TimeSpan t) => t.TotalMinutes < 1 ? "now" : t.TotalHours < 1 ? $"{t.TotalMinutes:0} min" : t.TotalDays < 1 ? $"{t.TotalHours:0} h" : $"{t.TotalDays:0} d";
}

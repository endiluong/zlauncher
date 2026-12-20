using System.Diagnostics;
using System.Globalization;

namespace ZHome;

/// <summary>CPU (share of the whole machine, 0-100) and memory of one service.</summary>
sealed record Usage(double Cpu, double Bytes);

/// <summary>
/// Reads CPU and memory from one machine over SSH: a single read-only command covers all of its services.
/// A service says where to look with "docker:text" (containers whose name contains it) or "user:name" (all processes of that user).
/// </summary>
sealed class HostUsage(string target, bool docker, bool users)
{
    public string Target => target;

    // One line each: "cores 4", "docker my-site 0.52% 180.3MiB / 3.8GiB", "user bot 1.3% 412345KiB". CPU is per core here.
    const string Cores = "export LC_ALL=C; echo cores $(nproc); ";
    const string Docker = "docker stats --no-stream --format 'docker {{.Name}} {{.CPUPerc}} {{.MemUsage}}'; ";
    const string Users = "top -b -n 2 -d 1 -w 200 | awk '/^top -/{i++} i==2 && $1+0>0 {m=$6+0; if($6~/g$/)m*=1048576; else if($6~/m$/)m*=1024; c[$2]+=$9; r[$2]+=m} "
        + "END{for(u in c) printf \"user %s %s%% %dKiB\\n\",u,c[u],r[u]}'; ";

    Dictionary<string, Usage> _last = new();
    int _failures;
    long _next;

    public Usage? For(string source)
    {
        int colon = source.IndexOf(':');
        if (colon < 0) return null;
        string kind = source[..(colon + 1)].ToLowerInvariant(), name = source[(colon + 1)..].Trim();
        if (name.Length == 0) return null;
        var found = _last.Where(u => u.Key.StartsWith(kind) && (kind == "docker:"
            ? u.Key[kind.Length..].Contains(name, StringComparison.OrdinalIgnoreCase)
            : u.Key[kind.Length..].Equals(name, StringComparison.OrdinalIgnoreCase))).Select(u => u.Value).ToList();
        return found.Count == 0 ? null : new Usage(found.Sum(u => u.Cpu), found.Sum(u => u.Bytes));
    }

    /// <summary>Reads again every 20 s. Old numbers are dropped after two failures in a row.</summary>
    public async Task RunIfDueAsync()
    {
        if (Environment.TickCount64 < _next) return;
        _next = long.MaxValue;
        var (_, text) = await Ssh.RunAsync(target, Cores + (docker ? Docker : "") + (users ? Users : ""));
        var read = Parse(text);
        if (read.Count > 0) { _failures = 0; _last = read; }
        else if (++_failures >= 2) _last = new();
        _next = Environment.TickCount64 + (_failures > 2 ? 60_000 : 20_000);
    }

    public static Dictionary<string, Usage> Parse(string text)
    {
        var result = new Dictionary<string, Usage>();
        double cores = 1;
        foreach (string line in text.Split('\n'))
        {
            var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (p.Length >= 2 && p[0] == "cores" && Number(p[1], out double n) && n >= 1) cores = n;
            else if (p.Length >= 4 && p[0] is "docker" or "user" && Number(p[2].TrimEnd('%'), out double cpu) && Bytes(p[3]) is { } bytes)
                result[p[0] + ":" + p[1]] = new Usage(cpu / cores, bytes);
        }
        return result;
    }

    static bool Number(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    static double? Bytes(string s)
    {
        int unit = s.TakeWhile(c => char.IsDigit(c) || c == '.').Count();
        if (!Number(s[..unit], out double v)) return null;
        return s[unit..] switch
        {
            "B" => v, "KiB" or "kB" => v * 1024, "MiB" or "MB" => v * (1 << 20), "GiB" or "GB" => v * (1 << 30), _ => null,
        };
    }
}

static class Ssh
{
    /// <summary>Runs a command with the PC's SSH key, without ever asking for a password. Exit code -1 = no answer in time.</summary>
    public static async Task<(int Code, string Text)> RunAsync(string target, string command)
    {
        if (target.Length == 0 || target.StartsWith('-')) return (-1, "");
        var info = new ProcessStartInfo("ssh.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-n", "-T", "-o", "BatchMode=yes", "-o", "ConnectTimeout=5", target, command }) info.ArgumentList.Add(a);
        Process? p = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            p = Process.Start(info)!;
            var err = p.StandardError.ReadToEndAsync(cts.Token);
            string text = (await p.StandardOutput.ReadToEndAsync(cts.Token)).Trim();
            await err;
            await p.WaitForExitAsync(cts.Token);
            return (p.ExitCode, text);
        }
        catch (OperationCanceledException) { try { p?.Kill(); } catch (InvalidOperationException) { } return (-1, ""); }
        catch (System.ComponentModel.Win32Exception) { return (-1, ""); } // no ssh.exe
        finally { p?.Dispose(); }
    }
}

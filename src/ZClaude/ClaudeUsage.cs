using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZClaude;

/// <summary>
/// Claude plan limits (5-hour and weekly), read by running Claude Code's own /usage command.
/// It makes no model call, and the sign-in stays with Claude Code: the widget never sees a token.
/// </summary>
sealed class ClaudeUsage
{
    /// <param name="Percent">Share of the limit used, 0-100.</param>
    /// <param name="ResetsAt">Local time of the reset, or null when the text couldn't be read as a time.</param>
    /// <param name="ResetText">The reset as Claude Code wrote it.</param>
    public sealed record Limit(double Percent, DateTime? ResetsAt, string ResetText);
    public sealed record Reading(Limit? Session, Limit? Week, DateTime At);

    const string UsageArguments = "-p /usage --output-format json --no-session-persistence --strict-mcp-config";
    static readonly TimeSpan Every = TimeSpan.FromMinutes(5), RetryEvery = TimeSpan.FromMinutes(1), Timeout = TimeSpan.FromSeconds(45);

    public const string SignInNeeded = "Sign in needed";

    DateTime _next = DateTime.MinValue;
    int _busy;

    /// <summary>Raised on a background thread after every attempt.</summary>
    public event Action? Updated;

    /// <summary>The last good reading; kept (and shown with its age) when a later one fails.</summary>
    public Reading? Last { get; private set; }
    /// <summary>Why there is no newer reading, or null when the last attempt worked.</summary>
    public string? Problem { get; private set; }

    public void RefreshSoon() => _next = DateTime.MinValue;

    /// <summary>Call often: starts a background reading when one is due.</summary>
    public void Poll()
    {
        if (DateTime.UtcNow < _next || Interlocked.Exchange(ref _busy, 1) == 1) return;
        Task.Run(async () =>
        {
            try
            {
                string text = ResultText(await RunAsync(UsageArguments));
                var reading = Parse(text, DateTime.Now);
                if (reading != null) Last = reading;
                Problem = reading != null ? null : await IsSignedOutAsync() ? SignInNeeded : "No plan usage";
            }
            catch (Exception ex)
            {
                if (Problem != "Can't reach Claude") App.Log("Claude usage: " + ex.Message);
                Problem = "Can't reach Claude";
            }
            finally
            {
                _next = DateTime.UtcNow + (Problem == null ? Every : RetryEvery);
                Volatile.Write(ref _busy, 0);
                Updated?.Invoke();
            }
        });
    }

    /// <summary>Signed out, /usage may say so or just print session costs, so ask Claude Code directly.</summary>
    static async Task<bool> IsSignedOutAsync()
    {
        using var json = JsonDocument.Parse(await RunAsync("auth status"));
        return json.RootElement.TryGetProperty("loggedIn", out var v) && v.ValueKind == JsonValueKind.False;
    }

    static async Task<string> RunAsync(string arguments)
    {
        string exe = FindClaude() ?? throw new FileNotFoundException("claude.exe not found");
        using var p = Process.Start(new ProcessStartInfo(exe, arguments)
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath(),
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
        }) ?? throw new InvalidOperationException("claude.exe did not start");
        p.StandardInput.Close();
        using var cts = new CancellationTokenSource(Timeout);
        try
        {
            var error = p.StandardError.ReadToEndAsync(cts.Token);
            string output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await error;
            await p.WaitForExitAsync(cts.Token);
            return output;
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { }
            throw new TimeoutException($"claude {arguments} timed out");
        }
    }

    /// <summary>The standalone install if there is one, else the newest copy that the Claude desktop app keeps.</summary>
    public static string? FindClaude()
    {
        string standalone = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".local\bin\claude.exe");
        if (File.Exists(standalone)) return standalone;

        // %LOCALAPPDATA%\Claude-Data\<package>\claude-code\<version>\<hash>\claude.exe; the version changes with every update.
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        if (!Directory.Exists(data)) return null;
        return Directory.EnumerateDirectories(data)
            .Select(d => Path.Combine(d, "claude-code")).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "claude.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true }))
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    static string ResultText(string output)
    {
        int start = output.IndexOf('{');
        if (start < 0) throw new FormatException("claude /usage printed no JSON");
        using var json = JsonDocument.Parse(output[start..].Trim());
        return json.RootElement.TryGetProperty("result", out var r) ? r.GetString() ?? "" : "";
    }

    /// <summary>Null when the text has no plan limits (signed out, or an API-key account).</summary>
    public static Reading? Parse(string text, DateTime now)
    {
        var session = ParseLimit(text, "Current session", now);
        var week = ParseLimit(text, "Current week (all models)", now);
        return session == null && week == null ? null : new Reading(session, week, now);
    }

    static Limit? ParseLimit(string text, string heading, DateTime now)
    {
        int start = text.IndexOf(heading, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += heading.Length;
        int end = text.IndexOf("Current ", start, StringComparison.OrdinalIgnoreCase); // the next limit
        string part = end < 0 ? text[start..] : text[start..end];

        var used = Regex.Match(part, @"(\d+(?:\.\d+)?)\s*%\s*used", RegexOptions.IgnoreCase);
        if (!used.Success) return null;
        var reset = Regex.Match(part, @"resets\s+(?:at\s+|on\s+)?([^\r\n]+)", RegexOptions.IgnoreCase);
        string resetText = reset.Success ? reset.Groups[1].Value.Trim() : "";
        return new Limit(double.Parse(used.Groups[1].Value, CultureInfo.InvariantCulture), ParseReset(resetText, now), resetText);
    }

    /// <summary>Reads "1:40pm", "Dec 24 at 1pm" or "Dec 24, 13:00", optionally followed by "(Area/City)".</summary>
    public static DateTime? ParseReset(string text, DateTime now)
    {
        var m = Regex.Match(text, @"^(?:(?<mon>[A-Z][a-z]{2})[a-z]*\.?\s+(?<day>\d{1,2})(?:,\s*\d{4})?(?:,|\s+at)?\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>[ap]m)?\b(?:.*\((?<tz>[^)]+)\))?", RegexOptions.IgnoreCase);
        if (!m.Success || (!m.Groups["m"].Success && !m.Groups["ap"].Success)) return null;

        var zone = TimeZoneInfo.Local;
        if (m.Groups["tz"].Success && !TimeZoneInfo.TryFindSystemTimeZoneById(m.Groups["tz"].Value, out zone!)) return null;
        var there = TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local, zone);

        int hour = int.Parse(m.Groups["h"].Value), minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value) : 0;
        if (m.Groups["ap"].Success) hour = hour % 12 + (m.Groups["ap"].Value.StartsWith("p", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        if (hour > 23 || minute > 59) return null;

        DateTime at;
        if (m.Groups["mon"].Success)
        {
            if (!DateTime.TryParseExact($"{m.Groups["mon"].Value} {m.Groups["day"].Value} {there.Year}", "MMM d yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out at)) return null;
            at = at.AddHours(hour).AddMinutes(minute);
            if (at < there.AddMonths(-6)) at = at.AddYears(1); // "Jan 2" read in December
        }
        else
        {
            at = there.Date.AddHours(hour).AddMinutes(minute);
            if (at < there.AddMinutes(-5)) at = at.AddDays(1);
        }
        at = DateTime.SpecifyKind(at, DateTimeKind.Unspecified);
        return zone.IsInvalidTime(at) ? null : TimeZoneInfo.ConvertTime(at, zone, TimeZoneInfo.Local);
    }
}

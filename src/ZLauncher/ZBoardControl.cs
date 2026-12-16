using System.Diagnostics;
using System.Net.Http;

namespace ZLauncher;

/// <summary>
/// ZBoard, the self-hosted board app. It runs on the home server, so the launcher only shows whether it answers and opens it.
/// It must not start the old copy in WSL: two ZBoards would share one Google Drive backup.
/// </summary>
static class ZBoardControl
{
    public const string Url = "https://zboard.coat-halosaur.ts.net";

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(4) };

    /// <summary>Any answer below 500 (even 401) means the server is up.</summary>
    public static async Task<bool> IsRunningAsync()
    {
        try
        {
            using var r = await Http.GetAsync(Url + "/", HttpCompletionOption.ResponseHeadersRead);
            return (int)r.StatusCode < 500;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return false; }
    }

    public static void Open() => Process.Start(new ProcessStartInfo(Url) { UseShellExecute = true });
}

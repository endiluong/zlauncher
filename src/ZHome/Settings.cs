using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ZHome;

/// <summary>One entry of the model dropdown.</summary>
sealed class ModelEntry
{
    public string Name { get; set; } = "";
    /// <summary>Small line shown while this model is ready, e.g. "Zorg can use it".</summary>
    public string Note { get; set; } = "";
    /// <summary>"Strata" or "Ollama".</summary>
    public string Kind { get; set; } = "Ollama";
    /// <summary>Strata: the run config (JSON). Its host and port are read from there. %VARS% are expanded.</summary>
    public string Profile { get; set; } = "";
    /// <summary>Ollama: the model's name, e.g. "qwen3:14b".</summary>
    public string Model { get; set; } = "";

    [JsonIgnore] public bool IsStrata => Kind.Equals("Strata", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Name;
}

/// <summary>One row of the Services widget.</summary>
sealed class ServiceEntry
{
    public string Name { get; set; } = "";
    /// <summary>"Http" (any answer below 500 is up), "Tcp" (Target = host:port) or "Ssh" (Target = user@host, exit code 0 is up).</summary>
    public string Type { get; set; } = "Http";
    public string Target { get; set; } = "";
    /// <summary>Ssh only: the command to run. Its first output line is shown, e.g. "idle".</summary>
    public string Command { get; set; } = "";
    /// <summary>Opened when the row is clicked. Http rows open Target when this is empty.</summary>
    public string Url { get; set; } = "";
    /// <summary>Where CPU and memory are read over SSH, e.g. "me@server". Empty: not shown.</summary>
    public string UsageHost { get; set; } = "";
    /// <summary>"docker:text" (containers whose name contains it) or "user:name" (all processes of that user).</summary>
    public string UsageOf { get; set; } = "";
}

sealed class WidgetPosition
{
    public string Monitor { get; set; } = "";
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
}

sealed class Settings
{
    public bool ShowLlm { get; set; } = true;
    public bool ShowServices { get; set; } = true;
    public bool ServicesExpanded { get; set; } = true;
    public bool Topmost { get; set; } = true;
    public bool Locked { get; set; }
    public double Opacity { get; set; } = 1.0;
    /// <summary>Colour laid over the acrylic (#AARRGGBB), as in ZMonitor.</summary>
    public string Tint { get; set; } = "#38000000";
    public string SelectedModel { get; set; } = "";
    /// <summary>Small line shown while no model is on, e.g. "Zorg uses the cloud".</summary>
    public string OffNote { get; set; } = "";
    public List<ModelEntry> Models { get; set; } = new();
    public List<ServiceEntry> Services { get; set; } = new();
    public Dictionary<string, WidgetPosition> Positions { get; set; } = new();

    /// <summary>%APPDATA%\ZHome, or the folder given with --settings (tests).</summary>
    public static string Dir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZHome");
    public static string FilePath => Path.Combine(Dir, "settings.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Null when the file can't be read (for example half-edited): callers keep what they have, so nobody's list is lost.</summary>
    public static Settings? TryLoad()
    {
        if (!File.Exists(FilePath)) return new();
        for (int attempt = 0; ; attempt++)
        {
            try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json); }
            catch (IOException) when (attempt < 4) { Thread.Sleep(50); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                App.Log("settings.json: " + ex.Message);
                return null;
            }
        }
    }

    /// <summary>
    /// Changes one thing: reads the file again first, so an edit made by Z Launcher or by hand in the meantime is kept.
    /// </summary>
    public void Change(Action<Settings> change)
    {
        change(this);
        if (TryLoad() is not { } file) return; // broken file: the user is editing it, don't overwrite
        change(file);
        file.Write();
    }

    void Write()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log("Saving settings: " + ex.Message); }
    }

    public void CreateIfMissing() { if (!File.Exists(FilePath)) Write(); }
}

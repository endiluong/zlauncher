using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace ZHome;

public partial class App : Application
{
    Mutex? _single;
    FileSystemWatcher? _watcher;
    DispatcherTimer? _reload;
    Settings _settings = new();
    LlmWindow? _llm;
    ServicesWindow? _services;

    void OnStartup(object sender, StartupEventArgs e)
    {
        // Tests: ZHome.exe --settings <folder>
        if (e.Args.Length >= 2 && e.Args[0] == "--settings") Settings.Dir = Path.GetFullPath(e.Args[1]);

        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception.ToString()); ex.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log(ex.ExceptionObject.ToString() ?? "");

        _single = new Mutex(true, @"Local\ZHome.SingleInstance", out bool first);
        if (!first) { Shutdown(); return; }

        _settings = Settings.TryLoad() ?? new();
        _settings.CreateIfMissing();

        // Z Launcher (or you, in an editor) changes settings.json; pick it up without a restart.
        _reload = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _reload.Tick += (_, _) => { _reload.Stop(); if (Settings.TryLoad() is { } s) { _settings = s; Apply(); } };
        _watcher = new FileSystemWatcher(Settings.Dir, "settings.json") { EnableRaisingEvents = true };
        FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(() => { _reload.Stop(); _reload.Start(); });
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Renamed += (s, a) => changed(s, a);

        try { Apply(); }
        catch (Exception ex) { Log("Startup: " + ex); Shutdown(1); } // don't stay behind without a window
    }

    /// <summary>Shows or closes the two widgets. With both off there is nothing to do, so the app ends.</summary>
    void Apply()
    {
        Toggle(ref _llm, _settings.ShowLlm, () => new LlmWindow(_settings));
        Toggle(ref _services, _settings.ShowServices, () => new ServicesWindow(_settings));
        if (_llm == null && _services == null) Shutdown();
    }

    void Toggle<T>(ref T? window, bool show, Func<T> create) where T : WidgetWindow
    {
        if (!show) { window?.Close(); window = null; }
        else if (window == null) { window = create(); window.Show(); }
        else window.Apply(_settings);
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "log.txt"), $"{DateTime.Now:s} {message}{Environment.NewLine}");
        }
        catch { }
    }
}

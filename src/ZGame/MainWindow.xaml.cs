using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ZMonitor; // Native.cs is shared with ZMonitor
using ZWidgets;

namespace ZGame;

public sealed class GameSettings : WidgetSettings
{
    /// <summary>Keys of the apps to close (install folder or Store package); null until the user's first choice.</summary>
    public List<string>? Close { get; set; }
    public bool ListOpen { get; set; } = true;
    /// <summary>On, and what to reopen. Saved, so that restarting the widget or the PC doesn't lose it.</summary>
    public bool On { get; set; }
    public long FreedBytes { get; set; }
    internal List<ClosedApp> ClosedApps { get; set; } = new();
    /// <summary>JSON form of <see cref="ClosedApps"/>.</summary>
    public List<string[]> Closed
    {
        get => ClosedApps.Select(a => new[] { a.Key, a.Name, a.Path, a.Arguments, a.AppId ?? "" }).ToList();
        set => ClosedApps = value.Where(a => a.Length == 5).Select(a => new ClosedApp(a[0], a[1], a[2], a[3], a[4].Length > 0 ? a[4] : null)).ToList();
    }
}

public partial class MainWindow : GlassWidget
{
    public const string AppName = "ZGame";

    sealed record Row(string Key, string Name, string Size, bool Ticked, bool CanTick);

    readonly GameSettings _settings;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    List<RunningApp> _apps = new();
    (ulong Idle, ulong Total) _cpu;
    bool _busy, _scanning;
    int _tick;

    public MainWindow() : this(WidgetSettings.Load<GameSettings>(AppName)) { }

    MainWindow(GameSettings settings) : base(AppName, settings)
    {
        _settings = settings;
        InitializeComponent();
        ApplyOptions();
        _timer.Tick += async (_, _) =>
        {
            ShowLoad();
            // The app list is only needed while choosing; look less often than at the numbers.
            if (!_settings.On && !_busy && _settings.ListOpen && ++_tick % 3 == 0) await RefreshApps();
        };
        Loaded += async (_, _) => { ShowLoad(); await RefreshApps(); _timer.Start(); };
        ShowState(null);
    }

    protected override Border? Glass => Root;

    protected override void ApplyOptions()
    {
        base.ApplyOptions();
        MenuTopmost.IsChecked = _settings.Topmost;
        MenuLocked.IsChecked = _settings.Locked;
    }

    void OnTopmostClick(object s, RoutedEventArgs e) => SetTopmost(MenuTopmost.IsChecked);
    void OnLockClick(object s, RoutedEventArgs e) => SetLocked(MenuLocked.IsChecked);
    void OnExitClick(object s, RoutedEventArgs e) => Close();

    // ---------- choosing apps ----------

    bool IsTicked(string key) => _settings.Close?.Contains(key, StringComparer.OrdinalIgnoreCase) ?? AppCloser.IsSafeDefault(key);

    async Task RefreshApps()
    {
        if (_scanning) return;
        _scanning = true;
        try { _apps = await Task.Run(AppCloser.List); }
        finally { _scanning = false; }
        ShowList();
    }

    void OnTick(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        string key = ((Row)box.DataContext).Key;
        if (box.IsChecked == IsTicked(key)) return; // set by the list itself
        _settings.Close ??= _apps.Select(a => a.Key).Where(AppCloser.IsSafeDefault).ToList();
        _settings.Close.RemoveAll(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (box.IsChecked == true) _settings.Close.Add(key);
        SaveOptions();
        ShowSummary();
    }

    void OnListToggle(object sender, RoutedEventArgs e)
    {
        _settings.ListOpen = !_settings.ListOpen;
        SaveOptions();
        ShowList();
    }

    void ShowList()
    {
        ListBody.Visibility = _settings.ListOpen ? Visibility.Visible : Visibility.Collapsed;
        ListChevron.Text = _settings.ListOpen ? "\uE70D" : "\uE76C"; // ChevronDown / ChevronRight
        ListTitle.Text = _settings.On ? "CLOSED APPS" : "APPS TO CLOSE";
        var rows = _settings.On
            ? _settings.ClosedApps.Select(a => new Row(a.Key, a.Name, "", true, false)).ToList()
            : _apps.Select(a => new Row(a.Key, a.Name, Size(a.Bytes), IsTicked(a.Key), !_busy)).ToList();
        if (Apps.ItemsSource is not List<Row> shown || !shown.SequenceEqual(rows)) Apps.ItemsSource = rows;
        ShowSummary();
    }

    void ShowSummary()
    {
        var ticked = _apps.Where(a => IsTicked(a.Key)).ToList();
        ListSummary.Text = _settings.On ? $"{_settings.ClosedApps.Count}"
            : ticked.Count == 0 ? "none ticked" : $"{ticked.Count} · {Size(ticked.Sum(a => a.Bytes))}";
    }

    static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : $"{bytes >> 20} MB";

    // ---------- on / off ----------

    async void OnGameSwitch(object sender, RoutedEventArgs e)
    {
        bool on = GameSwitch.IsChecked == true;
        if (_busy || on == _settings.On) return;
        _busy = true;
        GameSwitch.IsEnabled = false;
        string? note = null;
        try { note = on ? await TurnOn() : await TurnOff(); }
        catch (Exception ex) { WidgetSettings.Log(AppName, ex.ToString()); note = "Something went wrong"; }
        finally
        {
            _busy = false;
            GameSwitch.IsEnabled = true;
            SaveOptions();
            ShowState(note);
            await RefreshApps();
        }
    }

    async Task<string?> TurnOn()
    {
        await RefreshApps();
        var chosen = _apps.Where(a => IsTicked(a.Key)).ToList();
        if (chosen.Count == 0) return "Tick an app first";

        Status.Text = $"Closing {chosen.Count} {(chosen.Count == 1 ? "app" : "apps")}...";
        ulong before = Memory().ullAvailPhys;
        // In parallel: every app gets the full waiting time without holding up the others.
        var results = await Task.WhenAll(chosen.Select(a => Task.Run(() => AppCloser.Close(a.Key, TimeSpan.FromSeconds(8)))));
        _settings.ClosedApps = results.OfType<ClosedApp>().ToList();
        _settings.On = _settings.ClosedApps.Count > 0;
        SaveOptions(); // before anything else can fail: this is what "off" reopens

        await Task.Delay(1500); // Windows takes a moment to hand the memory back
        _settings.FreedBytes = Math.Max(0, (long)Memory().ullAvailPhys - (long)before);

        var open = chosen.Where((_, i) => results[i] == null).Select(a => a.Name).ToList();
        return open.Count == 0 ? null : open.Count == 1 ? $"{open[0]} is still open" : $"{open.Count} apps are still open";
    }

    async Task<string?> TurnOff()
    {
        Status.Text = "Reopening your apps...";
        var failed = new List<ClosedApp>();
        foreach (var app in _settings.ClosedApps)
        {
            try { await Task.Run(() => AppCloser.Reopen(app)); }
            catch (Exception ex) { failed.Add(app); WidgetSettings.Log(AppName, $"Reopen {app.Name}: {ex.Message}"); }
        }
        _settings.On = false;
        _settings.ClosedApps = new();
        return failed.Count == 0 ? null : $"Couldn't reopen {failed[0].Name}" + (failed.Count > 1 ? $" +{failed.Count - 1}" : "");
    }

    void ShowState(string? note)
    {
        GameSwitch.IsChecked = _settings.On;
        Status.Text = note ?? (_settings.On ? "On" : "Off");
        Status.ToolTip = note;
        Freed.Text = _settings.On ? (_settings.FreedBytes / (double)(1L << 30)).ToString("0.0") : "--";
        ShowList();
    }

    // ---------- load ----------

    void ShowLoad()
    {
        RamFree.Text = (Memory().ullAvailPhys / (double)(1L << 30)).ToString("0.0");
        GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
        ulong total = kernel + user; // kernel time includes idle time
        if (_cpu.Total > 0 && total > _cpu.Total)
            Cpu.Text = (100.0 * (1 - (idle - _cpu.Idle) / (double)(total - _cpu.Total))).ToString("0");
        _cpu = (idle, total);
    }

    static Native.MEMORYSTATUSEX Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        Native.GlobalMemoryStatusEx(ref m);
        return m;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}

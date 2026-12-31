using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZHome;

public partial class ServicesWindow : WidgetWindow
{
    sealed record Row(string Name, string Detail, Brush Dot, Brush DetailBrush, string? Tip, string Url, string Cpu, string Ram, double CpuWidth, double RamWidth);

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    List<ServiceCheck> _checks = new();
    List<HostUsage> _hosts = new();
    string _list = "\0";

    internal ServicesWindow(Settings settings)
    {
        InitializeComponent();
        Setup("Services", settings, "Edit the service list...");
        _timer.Tick += (_, _) => Tick();
        Loaded += (_, _) => { _timer.Start(); Tick(); };
        Closed += (_, _) => _timer.Stop();
    }

    internal override void Apply(Settings settings)
    {
        base.Apply(settings);
        string list = string.Join('\n', settings.Services.Select(s => $"{s.Name}|{s.Type}|{s.Target}|{s.Command}|{s.Url}|{s.UsageHost}|{s.UsageOf}"));
        if (list != _list)
        {
            _list = list;
            _checks = settings.Services.Select(s => new ServiceCheck(s)).ToList();
            // One reader per machine, however many of its services are listed.
            _hosts = settings.Services.Where(s => s.UsageHost.Length > 0 && s.UsageOf.Contains(':')).GroupBy(s => s.UsageHost)
                .Select(g => new HostUsage(g.Key, g.Any(s => IsDocker(s.UsageOf)), g.Any(s => !IsDocker(s.UsageOf)))).ToList();
            if (IsLoaded) Tick();
        }
        Render();
    }

    static bool IsDocker(string source) => source.StartsWith("docker:", StringComparison.OrdinalIgnoreCase);

    /// <summary>Starts every check that is due. They run side by side, so one slow service doesn't hold up the rest.</summary>
    void Tick()
    {
        foreach (var check in _checks) _ = RunAsync(check);
        if (Current.ServicesExpanded) foreach (var host in _hosts) _ = host.RunIfDueAsync(); // Render picks the numbers up
        Render();
    }

    async Task RunAsync(ServiceCheck check)
    {
        string before = check.Detail;
        await check.RunIfDueAsync();
        if (check.Detail != before) Render();
    }

    void Render()
    {
        bool open = Current.ServicesExpanded, any = _checks.Count > 0;
        int up = _checks.Count(c => c.Up == true), down = _checks.Count(c => c.Up == false);
        Summary.Text = any ? $"{up} / {_checks.Count} up" : "";
        Summary.Foreground = Res(down > 0 ? "SoftRed" : "Text");
        Chevron.Text = open ? "\uE70D" : "\uE76C";
        Empty.Visibility = !any && open ? Visibility.Visible : Visibility.Collapsed;
        Rows.Visibility = any && open ? Visibility.Visible : Visibility.Collapsed;
        UsageHeader.Visibility = any && open && _hosts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!open) return;

        var rows = _checks.Select(c =>
        {
            string url = c.Entry.Url.Length > 0 ? c.Entry.Url : c.Entry.Type.Equals("Http", StringComparison.OrdinalIgnoreCase) ? c.Entry.Target : "";
            bool measured = c.Entry.UsageHost.Length > 0 && c.Up != false;
            var usage = measured ? _hosts.FirstOrDefault(h => h.Target == c.Entry.UsageHost)?.For(c.Entry.UsageOf) : null;
            // With usage shown, the answer time is noise; a state such as "idle" still helps.
            string detail = measured && c.Detail.EndsWith(" ms") ? "" : c.Detail;
            return new Row(c.Entry.Name, detail, Res(c.Up switch { true => "Green", false => "Red", _ => "Faint" }),
                Res(c.Up == false ? "SoftRed" : "Dim"), url.Length > 0 ? "Open " + c.Entry.Name : null, url,
                !measured ? "" : usage == null ? "--" : usage.Cpu is > 0 and < 10 ? $"{usage.Cpu:0.0}%" : $"{usage.Cpu:0}%",
                !measured ? "" : usage == null ? "--" : usage.Bytes >= 1 << 30 ? $"{usage.Bytes / (1 << 30):0.0} GB" : $"{usage.Bytes / (1 << 20):0} MB",
                measured ? 44 : 0, measured ? 58 : 0);
        }).ToList();
        if (Rows.ItemsSource is not List<Row> shown || !shown.SequenceEqual(rows)) Rows.ItemsSource = rows;
    }

    Brush Res(string key) => (Brush)FindResource(key);

    void OnToggle(object sender, RoutedEventArgs e)
    {
        bool open = !Current.ServicesExpanded;
        Current.Change(s => s.ServicesExpanded = open);
        Render();
    }

    void OnOpen(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is Row { Url: { Length: > 0 } url } && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }
}

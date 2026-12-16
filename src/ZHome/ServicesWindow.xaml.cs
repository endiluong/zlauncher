using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZHome;

public partial class ServicesWindow : WidgetWindow
{
    sealed record Row(string Name, string Detail, Brush Dot, Brush DetailBrush, string? Tip, string Url);

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    List<ServiceCheck> _checks = new();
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
        string list = string.Join('\n', settings.Services.Select(s => $"{s.Name}|{s.Type}|{s.Target}|{s.Command}|{s.Url}"));
        if (list != _list)
        {
            _list = list;
            _checks = settings.Services.Select(s => new ServiceCheck(s)).ToList();
            if (IsLoaded) Tick();
        }
        Render();
    }

    /// <summary>Starts every check that is due. They run side by side, so one slow service doesn't hold up the rest.</summary>
    void Tick()
    {
        foreach (var check in _checks) _ = RunAsync(check);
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
        if (!open) return;

        var rows = _checks.Select(c =>
        {
            string url = c.Entry.Url.Length > 0 ? c.Entry.Url : c.Entry.Type.Equals("Http", StringComparison.OrdinalIgnoreCase) ? c.Entry.Target : "";
            return new Row(c.Entry.Name, c.Detail, Res(c.Up switch { true => "Green", false => "Red", _ => "Faint" }),
                Res(c.Up == false ? "SoftRed" : "Dim"), url.Length > 0 ? "Open " + c.Entry.Name : null, url);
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

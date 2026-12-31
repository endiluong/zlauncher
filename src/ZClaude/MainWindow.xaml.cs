using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ZWidgets;

namespace ZClaude;

public partial class MainWindow : GlassWidget
{
    readonly WidgetSettings _settings;
    readonly ClaudeUsage _usage = new();
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(15) };

    public MainWindow() : this(WidgetSettings.Load<WidgetSettings>(App.Name)) { }

    MainWindow(WidgetSettings settings) : base(App.Name, settings)
    {
        _settings = settings;
        InitializeComponent();
        ApplyOptions();
        _usage.Updated += () => Dispatcher.BeginInvoke(Refresh);
        _timer.Tick += (_, _) => { _usage.Poll(); Refresh(); };
        Loaded += (_, _) => { _usage.Poll(); Refresh(); _timer.Start(); };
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
    void OnRefreshClick(object s, RoutedEventArgs e) { _usage.RefreshSoon(); _usage.Poll(); }

    /// <summary>Opens Claude Code's own sign-in in a console window; it hands over to the browser.</summary>
    void OnSignInClick(object s, RoutedEventArgs e)
    {
        if (ClaudeUsage.FindClaude() is { } exe)
            Process.Start(new ProcessStartInfo(exe, "auth login") { UseShellExecute = true });
    }

    // ---------- data ----------

    void Refresh() => Render(_usage.Last, _usage.Problem, DateTime.Now);

    void Render(ClaudeUsage.Reading? r, string? problem, DateTime now)
    {
        // Past its reset a percentage is out of date: show nothing until the next reading.
        static ClaudeUsage.Limit? Current(ClaudeUsage.Limit? l, DateTime now) => l?.ResetsAt <= now ? null : l;
        var session = Current(r?.Session, now);
        var week = Current(r?.Week, now);

        Session.Text = session?.Percent.ToString("0") ?? "--";
        Week.Text = week?.Percent.ToString("0") ?? "--";
        SessionReset.Text = ResetIn(session, now);
        WeekReset.Text = ResetIn(week, now);
        UsageRings.SetValues(session?.Percent, week?.Percent);

        bool signIn = problem == ClaudeUsage.SignInNeeded;
        MenuSignIn.Visibility = signIn ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = signIn ? "Right-click > Sign in to Claude Code" : null;

        int age = r == null ? 0 : (int)(now - r.At).TotalMinutes;
        Status.Text = signIn || r == null ? problem ?? "Checking..."
            : age < 10 ? "" // normal: read every 5 minutes
            : age < 60 ? $"{age} min ago" : $"{age / 60} h ago";
    }

    static string ResetIn(ClaudeUsage.Limit? l, DateTime now)
    {
        if (l == null) return "";
        if (l.ResetsAt is not { } at) return l.ResetText;
        var left = at - now;
        return left.TotalDays >= 1 ? $"{left.Days}d {left.Hours}h left"
            : left.TotalHours >= 1 ? $"{left.Hours}h {left.Minutes}m left"
            : $"{Math.Max(1, left.Minutes)}m left";
    }
}

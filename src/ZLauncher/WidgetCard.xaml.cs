using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace ZLauncher;

public partial class WidgetCard : UserControl
{
    WidgetControl? _widget;
    bool _refreshing;

    public WidgetCard() => InitializeComponent();

    /// <summary>Exe, settings folder and window name, e.g. "ZClaude".</summary>
    public string Widget { set => _widget = new WidgetControl(value); }
    public string Title { set => TitleText.Text = value; }
    public string Blurb { set => BlurbText.Text = value; }
    /// <summary>Segoe Fluent Icons character.</summary>
    public string Icon { set => Glyph.Text = value; }
    public Brush Tint { set => Badge.Background = value; }

    public void Refresh()
    {
        if (_widget == null) return;
        _refreshing = true; // changes made here must not be written back
        try
        {
            bool installed = _widget.IsInstalled, running = _widget.IsRunning;
            var s = _widget.Read();
            StatusText.Text = !installed ? "Not installed (run build.cmd)" : running ? "Running" : "Off";
            Dot.Fill = (Brush)FindResource(running ? "Green" : "Faint");
            OnSwitch.IsEnabled = AutostartSwitch.IsEnabled = installed;
            OnSwitch.IsChecked = running;
            TopmostSwitch.IsChecked = ZMonitorControl.Get(s, "Topmost", true);
            LockSwitch.IsChecked = ZMonitorControl.Get(s, "Locked", false);
            AutostartSwitch.IsChecked = _widget.Autostart;
        }
        finally { _refreshing = false; }
    }

    void OnSwitched(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _widget == null) return;
        if (OnSwitch.IsChecked == true) _widget.Start(); else _widget.Quit();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        t.Tick += (_, _) => { t.Stop(); Refresh(); };
        t.Start();
    }

    void OnOption(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        var sw = (ToggleButton)sender;
        _widget?.Update((string)sw.Tag, sw.IsChecked == true);
    }

    void OnAutostart(object sender, RoutedEventArgs e)
    {
        if (!_refreshing && _widget != null) _widget.Autostart = AutostartSwitch.IsChecked == true;
    }
}

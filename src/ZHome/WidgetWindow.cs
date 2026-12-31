using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using ZMonitor;

namespace ZHome;

/// <summary>The frosted, draggable widget window: same glass, menu and position handling as ZMonitor, one per widget.</summary>
public class WidgetWindow : Window
{
    internal Settings Current { get; private set; } = new();
    readonly MenuItem _topmost = new() { Header = "Always on top", IsCheckable = true };
    readonly MenuItem _locked = new() { Header = "Lock position", IsCheckable = true };
    string _key = "";
    IntPtr _hwnd;
    bool _positioned;

    internal void Setup(string key, Settings settings, string editHeader)
    {
        _key = key;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/z.ico"));
        Width = 300;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.SingleBorderWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -20000;
        Background = Brushes.Transparent;
        Foreground = (Brush)FindResource("Text");
        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI");
        UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            GlassFrameThickness = new Thickness(-1), CaptionHeight = 0, ResizeBorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false, NonClientFrameEdges = NonClientFrameEdges.None,
        });

        _topmost.Click += (_, _) => { bool on = _topmost.IsChecked; Current.Change(s => s.Topmost = on); };
        _locked.Click += (_, _) => { bool on = _locked.IsChecked; Current.Change(s => s.Locked = on); };
        var edit = new MenuItem { Header = editHeader };
        edit.Click += (_, _) => Process.Start(new ProcessStartInfo("notepad.exe", $"\"{Settings.FilePath}\""));
        var hide = new MenuItem { Header = "Hide (show again from Z Launcher)" };
        hide.Click += (_, _) => Current.Change(s => { if (_key == "Llm") s.ShowLlm = false; else s.ShowServices = false; });
        ContextMenu = new ContextMenu();
        foreach (Control item in new Control[] { _topmost, _locked, edit, new Separator(), hide }) ContextMenu.Items.Add(item);

        MouseLeftButtonDown += OnDrag;
        ContentRendered += OnFirstRender;
        SizeChanged += (_, _) => KeepOnScreen();
        Apply(settings);
    }

    /// <summary>Takes over changed settings. Widgets override this to rebuild their lists.</summary>
    internal virtual void Apply(Settings settings)
    {
        Current = settings;
        Topmost = _topmost.IsChecked = settings.Topmost;
        _locked.IsChecked = settings.Locked;
        Opacity = Math.Clamp(settings.Opacity, 0.3, 1);
        if (Content is Border root)
            try { root.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(settings.Tint)); }
            catch (FormatException) { }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var src = HwndSource.FromHwnd(_hwnd);
        src.CompositionTarget.BackgroundColor = Colors.Transparent;
        src.AddHook(KeepActiveLook);

        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, new IntPtr((ex | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW));
        long style = Native.GetWindowLongPtr(_hwnd, Native.GWL_STYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_STYLE, new IntPtr(style & ~Native.WS_SYSMENU));

        int on = 1, round = Native.DWMWCP_ROUND, border = 0x00403C3A, backdrop = Native.DWMSBT_TRANSIENTWINDOW;
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_BORDER_COLOR, ref border, 4);
        var m = new Native.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Native.DwmExtendFrameIntoClientArea(_hwnd, ref m);
        Native.DwmSetWindowAttribute(_hwnd, Native.DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, 4);
    }

    /// <summary>
    /// The widget opens without taking the focus, so Windows would paint the flat "inactive" glass until the first click.
    /// Telling the frame it is active gives it the acrylic right away, without activating the window.
    /// </summary>
    void ShowActiveLook() => Native.DefWindowProc(_hwnd, Native.WM_NCACTIVATE, new IntPtr(1), IntPtr.Zero);

    static IntPtr KeepActiveLook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != Native.WM_NCACTIVATE || wParam != IntPtr.Zero) return IntPtr.Zero;
        handled = true;
        return Native.DefWindowProc(hwnd, msg, new IntPtr(1), lParam);
    }

    // ---------- position ----------

    void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (Current.Locked || e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        SavePosition();
    }

    void OnFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstRender;
        ShowActiveLook();
        var monitors = Native.GetMonitors();
        if (monitors.Count == 0 || !Native.GetWindowRect(_hwnd, out var r)) return;
        int w = r.Right - r.Left;
        if (!(Current.Positions.TryGetValue(_key, out var p) && monitors.Any(m => m.Device == p.Monitor)))
        {
            // First run (or saved monitor gone): left of where ZMonitor starts, the two widgets below each other.
            var mon = monitors.FirstOrDefault(m => !m.Primary) ?? monitors[0];
            p = new WidgetPosition
            {
                Monitor = mon.Device,
                OffsetX = mon.Work.Right - mon.Bounds.Left - 2 * w - 40,
                OffsetY = mon.Work.Top - mon.Bounds.Top + 24 + (_key == "Llm" ? 0 : w * 2 / 3),
            };
            Current.Positions[_key] = p;
        }
        _positioned = true;
        KeepOnScreen();
    }

    /// <summary>The saved position is the anchor; a widget that grows past the screen edge slides back just enough.</summary>
    void KeepOnScreen()
    {
        if (!_positioned || !Current.Positions.TryGetValue(_key, out var p)) return;
        var mon = Native.GetMonitors().FirstOrDefault(m => m.Device == p.Monitor);
        if (mon == null || !Native.GetWindowRect(_hwnd, out var r)) return;
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        int x = Math.Max(mon.Bounds.Left, Math.Min(mon.Bounds.Left + p.OffsetX, mon.Bounds.Right - w));
        int y = Math.Max(mon.Work.Top, Math.Min(mon.Bounds.Top + p.OffsetY, mon.Work.Bottom - h));
        if (x != r.Left || y != r.Top)
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    void SavePosition()
    {
        if (!Native.GetWindowRect(_hwnd, out var r) || Native.MonitorOf(_hwnd) is not { } mon) return;
        var p = new WidgetPosition { Monitor = mon.Device, OffsetX = r.Left - mon.Bounds.Left, OffsetY = r.Top - mon.Bounds.Top };
        Current.Change(s => s.Positions[_key] = p);
    }
}

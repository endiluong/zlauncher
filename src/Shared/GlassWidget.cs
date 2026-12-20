using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using ZMonitor; // Native.cs is shared with ZMonitor

namespace ZWidgets;

/// <summary>Settings every small widget has. Stored in %APPDATA%\(widget name)\settings.json.</summary>
public class WidgetSettings
{
    /// <summary>Monitor device name, e.g. \\.\DISPLAY2.</summary>
    public string? Monitor { get; set; }
    /// <summary>Offset of the window's top-left from that monitor's top-left, in physical pixels.</summary>
    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public bool HasPosition { get; set; }
    public bool Topmost { get; set; } = true;
    public bool Locked { get; set; }
    public double Opacity { get; set; } = 1.0;
    /// <summary>Colour laid over the acrylic (#AARRGGBB), like ZMonitor's.</summary>
    public string Tint { get; set; } = "#38000000";

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Dir(string widget) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), widget);

    public static T Load<T>(string widget) where T : WidgetSettings, new()
    {
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(Dir(widget), "settings.json"))) ?? new(); }
        catch { return new(); }
    }

    public void Save(string widget)
    {
        try
        {
            Directory.CreateDirectory(Dir(widget));
            File.WriteAllText(Path.Combine(Dir(widget), "settings.json"), JsonSerializer.Serialize(this, GetType(), Json));
        }
        catch { /* best effort */ }
    }

    public static void Log(string widget, string message)
    {
        try
        {
            Directory.CreateDirectory(Dir(widget));
            File.AppendAllText(Path.Combine(Dir(widget), "log.txt"), $"{DateTime.Now:s} {message}{Environment.NewLine}");
        }
        catch { }
    }
}

/// <summary>
/// A small frosted-glass desktop widget: ZMonitor's window recipe, a remembered position, and the
/// "(name).Command" window message that Z Launcher posts (1 = reload settings.json, 2 = quit).
/// </summary>
public class GlassWidget : Window
{
    readonly string _name;
    readonly WidgetSettings _options;
    readonly int _commandMessage;
    IntPtr _hwnd;
    bool _positioned;

    protected GlassWidget(string name, WidgetSettings options)
    {
        (_name, _options) = (name, options);
        _commandMessage = Native.RegisterWindowMessage(name + ".Command");
        MouseLeftButtonDown += OnDrag;
        ContentRendered += OnFirstRender;
        SizeChanged += (_, _) => KeepOnScreen();
    }

    /// <summary>The border that carries the tint; set it before <see cref="ApplyOptions"/>.</summary>
    protected virtual System.Windows.Controls.Border? Glass => null;

    protected void SaveOptions() => _options.Save(_name);

    protected virtual void ApplyOptions()
    {
        Topmost = _options.Topmost;
        Opacity = Math.Clamp(_options.Opacity, 0.3, 1);
        try { if (Glass is { } g) g.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_options.Tint)); }
        catch (FormatException) { }
    }

    protected void SetTopmost(bool on) { Topmost = _options.Topmost = on; SaveOptions(); }
    protected void SetLocked(bool on) { _options.Locked = on; SaveOptions(); }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        var src = HwndSource.FromHwnd(_hwnd);
        src.CompositionTarget.BackgroundColor = Colors.Transparent;
        src.AddHook(WndProc);

        // Tool window: no taskbar button, not in Alt+Tab. No system menu: DWM would paint a close button on the glass.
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

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Keep the acrylic in its "active" look when focus moves away.
        if (msg == Native.WM_NCACTIVATE && wParam == IntPtr.Zero)
        {
            handled = true;
            return Native.DefWindowProc(hwnd, msg, new IntPtr(1), lParam);
        }
        if (msg == _commandMessage)
        {
            handled = true;
            if (wParam.ToInt32() == 2) { Close(); return IntPtr.Zero; }
            // Only what Z Launcher changes; everything else is owned by the widget.
            var s = WidgetSettings.Load<WidgetSettings>(_name);
            (_options.Topmost, _options.Locked, _options.Opacity, _options.Tint) = (s.Topmost, s.Locked, s.Opacity, s.Tint);
            ApplyOptions();
        }
        return IntPtr.Zero;
    }

    void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (_options.Locked || e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch (InvalidOperationException) { return; }
        SavePosition();
    }

    void OnFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= OnFirstRender;
        var monitors = Native.GetMonitors();
        if (monitors.Count == 0) return;
        Native.GetWindowRect(_hwnd, out var r);
        int w = r.Right - r.Left, h = r.Bottom - r.Top;

        var mon = _options.HasPosition ? monitors.FirstOrDefault(m => m.Device == _options.Monitor) : null;
        int x, y;
        if (mon != null) (x, y) = (mon.Bounds.Left + _options.OffsetX, mon.Bounds.Top + _options.OffsetY);
        else
        {
            // First run (or saved monitor gone).
            mon = monitors.FirstOrDefault(m => !m.Primary) ?? monitors[0];
            (x, y) = FirstPosition(mon, w, h);
        }
        x = Math.Clamp(x, mon.Bounds.Left, Math.Max(mon.Bounds.Left, mon.Bounds.Right - w));
        y = Math.Clamp(y, mon.Bounds.Top, Math.Max(mon.Bounds.Top, mon.Bounds.Bottom - h));
        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        SavePosition();
        _positioned = true;
    }

    /// <summary>Default: bottom-left, clear of ZMonitor's column on the right.</summary>
    private protected virtual (int X, int Y) FirstPosition(Native.Monitor mon, int w, int h) => (mon.Work.Left + 24, mon.Work.Bottom - h - 24);

    /// <summary>The saved position is the anchor: slide up when growing past the bottom, return when shrinking.</summary>
    void KeepOnScreen()
    {
        if (!_positioned) return;
        var mon = Native.GetMonitors().FirstOrDefault(m => m.Device == _options.Monitor);
        if (mon == null || !Native.GetWindowRect(_hwnd, out var r)) return;
        int x = mon.Bounds.Left + _options.OffsetX;
        int y = Math.Max(mon.Work.Top, Math.Min(mon.Bounds.Top + _options.OffsetY, mon.Work.Bottom - (r.Bottom - r.Top)));
        if (x != r.Left || y != r.Top)
            Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    void SavePosition()
    {
        var mon = Native.MonitorOf(_hwnd);
        if (mon == null || !Native.GetWindowRect(_hwnd, out var r)) return;
        _options.Monitor = mon.Device;
        _options.OffsetX = r.Left - mon.Bounds.Left;
        _options.OffsetY = r.Top - mon.Bounds.Top;
        _options.HasPosition = true;
        SaveOptions();
    }
}

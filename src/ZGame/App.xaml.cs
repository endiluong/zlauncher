using System.Windows;
using ZWidgets;

namespace ZGame;

public partial class App : Application
{
    public const string Name = "ZGame";
    Mutex? _single;

    void OnStartup(object sender, StartupEventArgs e)
    {
        DispatcherUnhandledException += (_, ex) => { Log(ex.Exception.ToString()); ex.Handled = true; };

        _single = new Mutex(true, Name + ".SingleInstance", out bool first);
        if (!first) { Shutdown(); return; }

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    public static void Log(string message) => WidgetSettings.Log(Name, message);
}

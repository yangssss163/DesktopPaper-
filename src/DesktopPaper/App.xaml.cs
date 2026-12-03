using System.Threading;
using System.Windows;

namespace DesktopPaper;

public partial class App : Application
{
    private Mutex? _mutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, "DesktopPaper.SingleInstance.Mutex", out bool created);
        if (!created)
        {
            MessageBox.Show("DesktopPaper 已经在运行了，看下任务栏右下角的托盘图标。",
                "DesktopPaper", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show("出了点问题：" + args.Exception.Message, "DesktopPaper",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

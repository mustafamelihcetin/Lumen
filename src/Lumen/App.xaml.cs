using Lumen.Core;
using System.Windows;

namespace Lumen;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // One Lumen at a time: a second launch just brings the first one forward.
        single = new Mutex(true, @"Local\Lumen.SingleInstance", out var first);
        if (!first)
        {
            NativeFocus.BringExisting("Lumen");
            Shutdown();
            return;
        }
        KillWithParent.Join();
        // Never close on an unexpected error: keep the window, tell the user, keep their work.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (MainWindow is MainWindow w) w.ShowToast("Bir şey ters gitti ama Lumen açık kaldı: " + args.Exception.Message);
        };
        base.OnStartup(e);
    }

    Mutex? single;

    protected override void OnExit(ExitEventArgs e)
    {
        single?.Dispose();
        base.OnExit(e);
    }
}

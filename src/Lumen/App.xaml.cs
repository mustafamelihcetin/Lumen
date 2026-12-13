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
        // Windows "show animations" off: no entrances, no pulsing, no slides. Same layout, nothing moves.
        if (!SystemParameters.ClientAreaAnimation)
        {
            Resources["Quick"] = new Duration(TimeSpan.Zero);
            Resources["Rise"] = new Style(typeof(FrameworkElement));
            Resources["Pulse"] = new Style(typeof(System.Windows.Controls.Border))
            {
                Setters =
                {
                    new Setter(System.Windows.Controls.Border.CornerRadiusProperty, new CornerRadius(14)),
                    new Setter(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))),
                },
            };
        }
        // Never close on an unexpected error: keep the window, tell the user, keep their work.
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (MainWindow is MainWindow w) w.ShowToast("Bu işlem tamamlanamadı; Lumen açık ve sohbetin yerinde. Tekrar dene, sürerse Lumen'i kapatıp aç.");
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

using System.Windows;

namespace Poe2Assistant.App;

public partial class App : Application
{
    Mutex? _single;
    Composition? _composition;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\Poe2Assistant.SingleInstance", out var first);
        if (!first) { MessageBox.Show("PoE2 Assistant is already running (see the tray icon)."); Shutdown(); return; }

        DispatcherUnhandledException += (_, ex) =>
        {
            _composition?.Notice("Unexpected error: " + ex.Exception.Message);
            ex.Handled = true; // keep the overlay alive; the game must never be affected by our errors
        };
        _composition = new Composition(this, e.Args);
        _composition.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _composition?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}

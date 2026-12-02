using System.Windows;
using System.Windows.Threading;
using ContainerManager.Core;

namespace ContainerManager;

public partial class App : Application
{
    public App()
    {
        Localized.ApplyLanguageOverride();
        // Fluent controls, Mica backdrop and light/dark theme that follow Windows settings.
        ThemeMode = ThemeMode.System;
        DispatcherUnhandledException += OnUnhandled;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // A file passed on the command line ("Apri con", drag onto the .exe) is added at once.
        var file = e.Args.FirstOrDefault(arg => !arg.StartsWith('-') && System.IO.File.Exists(arg));
        var window = new MainWindow(file);
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Cli.StopStreams();
        base.OnExit(e);
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Engine failures are shown where they happen; anything else must not close the app silently.
        MessageBox.Show(MainWindow, e.Exception.Message, "ContainerManager", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

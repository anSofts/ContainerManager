using ContainerManager.Core;

namespace ContainerManager.Linux;

public static class Program
{
    public const string AppId = "it.ansofts.ContainerManager";

    public static int Main(string[] args)
    {
        Localized.ApplyLanguageOverride();
        Adw.Module.Initialize();
        var app = Adw.Application.New(AppId, Gio.ApplicationFlags.HandlesOpen);
        MainWindow? window = null;
        MainWindow Window()
        {
            if (window is not null) return window;
            window = new MainWindow(app);
            // PNG of the window a few seconds after start, for screenshots and CI checks.
            if (Environment.GetEnvironmentVariable("CONTAINERMANAGER_SNAPSHOT") is { Length: > 0 } snapshot)
                window.SnapshotAfter(snapshot, 5000);
            if (Environment.GetEnvironmentVariable("CONTAINERMANAGER_SELFTEST") is { Length: > 0 } folder)
                SelfTest.Run(app, window, folder);
            return window;
        }

        app.OnActivate += (_, _) => Window().Present();
        // Files passed on the command line, by "Open with" or by the file manager.
        app.OnOpen += (_, e) =>
        {
            var main = Window();
            main.Present();
            var path = e.Files.Select(file => file.GetPath()).FirstOrDefault(p => p is not null && File.Exists(p));
            if (path is not null) main.OpenFile(path);
        };
        // Continuations of awaited engine calls return to the GTK main loop. GApplication reads
        // argv[0] as the program name, so it goes first or the first file would be lost.
        var code = app.RunWithSynchronizationContext([Environment.ProcessPath ?? "containermanager", .. args]);
        Cli.StopStreams();
        return code != 0 ? code : Environment.ExitCode;
    }
}

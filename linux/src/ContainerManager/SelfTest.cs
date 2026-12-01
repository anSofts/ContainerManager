using ContainerManager.Core;

namespace ContainerManager.Linux;

/// <summary>
/// CONTAINERMANAGER_SELFTEST=&lt;folder&gt;: opens every screen of the app, saves a PNG of each
/// in the folder and quits with 0, or with 1 when a screen fails. It runs against whatever
/// engines are configured (in CI and in the demos, fake CLIs), so GTK and libadwaita calls
/// are exercised at run time and not only compiled.
/// </summary>
internal static class SelfTest
{
    public static async void Run(Adw.Application app, MainWindow main, string folder)
    {
        var failures = new List<string>();
        Directory.CreateDirectory(folder);
        async Task Step(string name, Func<Task> show)
        {
            try
            {
                await show();
                await Task.Delay(1500);
                if (!main.Snapshot(Path.Combine(folder, name + ".png"))) failures.Add(name + ": istantanea non salvata");
            }
            catch (Exception error)
            {
                failures.Add(name + ": " + error);
            }
        }

        // Wait for engine discovery and the first list.
        await Task.Delay(4000);
        await Step("01-principale", () => Task.CompletedTask);
        await Step("02-configurazione", () =>
        {
            main.Inspector?.ShowTab("config");
            return Task.CompletedTask;
        });
        await Step("03-log", () =>
        {
            main.Inspector?.ShowTab("log", followLogs: true);
            return Task.CompletedTask;
        });
        main.Inspector?.ShowTab("state");

        var scope = main.Inspector?.Item.Id.Scope ?? new Scope(Engine.Docker, "default");
        CreatorDialog? creator = null;
        await Step("04-nuovo-container", () =>
        {
            creator = new CreatorDialog(scope, "Nota di esempio.", new NewContainer
            {
                Image = "nginx:alpine",
                Name = "web",
                Ports = [new() { Host = "8080", Container = "80" }],
                Variables = [new() { Name = "API_TOKEN", Value = "segreto" }],
                Volumes = [new() { Source = "web-data", Target = "/data" }],
            }, _ => { });
            creator.Present(main.Root);
            return Task.CompletedTask;
        });
        creator?.Close();

        if (main.Inspector?.Item is { } item && item.Id.Scope.Engine.RunsContainers())
        {
            EditorDialog? editor = null;
            await Step("05-modifica", async () =>
            {
                var config = await Backend.ConfigurationAsync(item);
                editor = new EditorDialog(item, config, () => { });
                editor.Present(main.Root);
            });
            editor?.Close();
        }

        SettingsDialog? settings = null;
        await Step("06-impostazioni", () =>
        {
            settings = new SettingsDialog(() => { });
            settings.Present(main.Root);
            return Task.CompletedTask;
        });
        settings?.Close();

        await Step("07-informazioni", () =>
        {
            main.Root.ActivateAction("win.about", null);
            return Task.CompletedTask;
        });

        foreach (var failure in failures) Console.Error.WriteLine("SELFTEST " + failure);
        Console.Error.WriteLine(failures.Count == 0 ? "SELFTEST OK" : $"SELFTEST FALLITO ({failures.Count})");
        Environment.ExitCode = failures.Count == 0 ? 0 : 1;
        Cli.StopStreams();
        app.Quit();
    }
}

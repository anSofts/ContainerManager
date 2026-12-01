using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>Where each engine CLI is found, with an optional user-chosen path.</summary>
internal sealed class SettingsDialog
{
    private readonly Adw.PreferencesDialog dialog = Adw.PreferencesDialog.New();
    private readonly Adw.PreferencesGroup group = Adw.PreferencesGroup.New();
    private readonly List<Widget> rows = [];
    private readonly System.Action changed;

    public SettingsDialog(System.Action changed)
    {
        this.changed = changed;
        dialog.SetTitle("Impostazioni");
        var page = Adw.PreferencesPage.New();
        page.SetTitle("Programmi");
        page.SetIconName("utilities-terminal-symbolic");
        group.SetTitle("Programmi a riga di comando");
        group.SetDescription("L’app usa le CLI ufficiali dei motori. Di norma le trova da sola nel PATH e nei percorsi standard; " +
                             "indica un percorso solo se si trovano altrove.");
        page.Add(group);
        var keys = Adw.PreferencesGroup.New();
        keys.SetTitle("Scorciatoie");
        keys.SetDescription("Ctrl+1/2/3 motore · F5 o Ctrl+R aggiorna · Ctrl+N crea container · Ctrl+O aggiungi da file · Ctrl+, impostazioni.");
        page.Add(keys);
        dialog.Add(page);
        dialog.OnClosed += (_, _) => this.changed();
        Fill();
    }

    public void Present(Widget parent) => dialog.Present(parent);

    public void Close() => dialog.ForceClose();

    private void Fill()
    {
        foreach (var row in rows) group.Remove(row);
        rows.Clear();
        foreach (var engine in Engines.All)
        {
            var command = engine.Command();
            var custom = ToolSettings.Executable(command);
            string location;
            try
            {
                location = Cli.Executable(command);
            }
            catch (Failure failure)
            {
                location = custom is null ? "Mancante" : failure.Message;
            }
            var row = Adw.ActionRow.New();
            row.SetUseMarkup(false);
            row.SetTitle($"{command} · {engine.Title()}");
            row.SetSubtitle(location + (custom is null ? " (rilevato automaticamente)" : " (percorso scelto)"));
            row.SetSubtitleSelectable(true);
            var choose = Gtk.Button.NewWithLabel("Scegli…");
            choose.SetValign(Align.Center);
            choose.OnClicked += async (_, _) =>
            {
                var chooser = FileDialog.New();
                chooser.SetTitle("Scegli il programma " + command);
                try
                {
                    var file = await chooser.OpenAsync(Ui.WindowOf(dialog));
                    if (file?.GetPath() is not { } path) return;
                    ToolSettings.SetExecutable(command, path);
                    Fill();
                }
                catch (GLib.GException)
                {
                    // Dismissed.
                }
            };
            var automatic = Gtk.Button.NewWithLabel("Automatico");
            automatic.SetValign(Align.Center);
            automatic.AddCssClass("flat");
            automatic.SetSensitive(custom is not null);
            automatic.OnClicked += (_, _) =>
            {
                ToolSettings.SetExecutable(command, null);
                Fill();
            };
            row.AddSuffix(choose);
            row.AddSuffix(automatic);
            group.Add(row);
            rows.Add(row);
        }
    }
}

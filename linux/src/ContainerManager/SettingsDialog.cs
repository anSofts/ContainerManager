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
        dialog.SetTitle(UiText.Settings);
        var page = Adw.PreferencesPage.New();
        page.SetTitle(UiText.Programs);
        page.SetIconName("utilities-terminal-symbolic");
        group.SetTitle(UiText.CommandLinePrograms);
        group.SetDescription(UiText.ProgramsText);
        page.Add(group);
        var keys = Adw.PreferencesGroup.New();
        keys.SetTitle(UiText.Shortcuts);
        keys.SetDescription(UiText.ShortcutsText);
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
                location = custom is null ? UiText.Missing : failure.Message;
            }
            var row = Adw.ActionRow.New();
            row.SetUseMarkup(false);
            row.SetTitle($"{command} · {engine.Title()}");
            row.SetSubtitle(location + " · " + (custom is null ? UiText.DetectedAutomatically : UiText.ChosenPath));
            row.SetSubtitleSelectable(true);
            var choose = Gtk.Button.NewWithLabel(UiText.Choose);
            choose.SetValign(Align.Center);
            choose.OnClicked += async (_, _) =>
            {
                var chooser = FileDialog.New();
                chooser.SetTitle(Localized.F(UiText.ChooseProgram, command));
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
            var automatic = Gtk.Button.NewWithLabel(UiText.Automatic);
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

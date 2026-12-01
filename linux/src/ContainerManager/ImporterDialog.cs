using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>
/// Turns an image archive or an exported file system into an image of the selected engine;
/// the caller then opens "Nuovo container" with it.
/// </summary>
internal sealed class ImporterDialog
{
    private readonly string path;
    private readonly Scope scope;
    private readonly Action<LoadedImage> loaded;
    private readonly Adw.Dialog dialog = Adw.Dialog.New();
    private readonly CancellationTokenSource analysis = new();
    private readonly Adw.ActionRow fileRow = Adw.ActionRow.New();
    private readonly Adw.EntryRow reference = Adw.EntryRow.New();
    private readonly Label summary = Ui.Text("");
    private readonly Label nested = Ui.Text("", "caption", "dim-label");
    private readonly Spinner analyzing = Spinner.New();
    private readonly LogPane output = new(100);
    private readonly Label error = Ui.ErrorLabel();
    private readonly Button startButton = Gtk.Button.NewWithLabel("Importa e continua…");
    private readonly Button cancelButton = Gtk.Button.NewWithLabel("Annulla");
    private readonly Spinner busy = Spinner.New();
    private ImportPlan? plan;
    private CancellationTokenSource? work;
    private LoadedImage? result;

    public ImporterDialog(string path, Scope scope, Action<LoadedImage> loaded)
    {
        this.path = path;
        this.scope = scope;
        this.loaded = loaded;
        dialog.SetTitle("Aggiungi container");
        dialog.SetContentWidth(580);
        dialog.SetContentHeight(460);

        var header = Adw.HeaderBar.New();
        header.SetShowEndTitleButtons(false);
        header.SetShowStartTitleButtons(false);
        cancelButton.OnClicked += (_, _) =>
        {
            if (work is { } running) running.Cancel();
            else dialog.Close();
        };
        startButton.AddCssClass("suggested-action");
        startButton.SetSensitive(false);
        startButton.OnClicked += (_, _) => Start();
        header.PackStart(cancelButton);
        header.PackEnd(startButton);
        header.PackEnd(busy);

        var group = Adw.PreferencesGroup.New();
        fileRow.SetUseMarkup(false);
        fileRow.SetTitle(Path.GetFileName(path));
        fileRow.SetSubtitle(path);
        fileRow.SetIconName("package-x-generic-symbolic");
        analyzing.SetSpinning(true);
        fileRow.AddSuffix(analyzing);
        group.Add(fileRow);
        reference.SetTitle("Nome della nuova immagine");
        reference.SetVisible(false);
        group.Add(reference);

        var body = Ui.VBox(12);
        body.Append(Ui.Text("Destinazione: " + scope.Title, "dim-label"));
        body.Append(group);
        body.Append(summary);
        body.Append(nested);
        body.Append(output.Widget);
        body.Append(error);
        summary.SetVisible(false);
        nested.SetVisible(false);
        output.Widget.SetVisible(false);
        body.Margins(12, 18);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(body);
        dialog.SetChild(view);
        dialog.OnClosed += (_, _) =>
        {
            analysis.Cancel();
            if (result is { } image) loaded(image);
        };
    }

    public void Present(Widget parent)
    {
        dialog.Present(parent);
        Analyze();
    }

    public void Close() => dialog.ForceClose();

    private async void Analyze()
    {
        try
        {
            var found = await Backend.AnalyzeImportAsync(path, analysis.Token);
            plan = found;
            summary.Set(found.Summary);
            nested.Set(found.Nested is null ? "" : "Archivio interno: " + found.Nested);
            reference.SetVisible(found.Kind == ImportKind.Filesystem);
            reference.SetText(Backend.SuggestedReference(path));
            startButton.SetLabel(found.Kind == ImportKind.Image ? "Carica e continua…" : "Importa e continua…");
            if (found.Kind == ImportKind.Compose) error.Set(Backend.ComposeUnsupported);
            else if (!scope.Engine.RunsContainers()) error.Set("Seleziona Docker o Podman: Kubernetes prende le immagini da un registro.");
            else if (scope.Context.Length == 0) error.Set("Nessun contesto disponibile per " + scope.Engine.Title() + ".");
            else startButton.SetSensitive(true);
        }
        catch (Failure failure)
        {
            error.Set(failure.Message);
        }
        catch (OperationCanceledException)
        {
        }
        analyzing.SetSpinning(false);
        analyzing.SetVisible(false);
    }

    private void SetRunning(bool running)
    {
        cancelButton.SetLabel(running ? "Interrompi" : "Annulla");
        startButton.SetSensitive(!running && plan is not null);
        reference.SetSensitive(!running);
        busy.SetSpinning(running);
        busy.SetVisible(running);
        dialog.SetCanClose(!running);
    }

    private async void Start()
    {
        if (plan is null) return;
        error.Set("");
        output.Clear();
        output.Widget.SetVisible(true);
        var buffer = new LogBuffer(32_768);
        var source = work = new CancellationTokenSource();
        var token = source.Token;
        SetRunning(true);
        var ticker = output.Follow(buffer);
        try
        {
            result = await Backend.PerformImportAsync(plan, scope, reference.GetText().Trim(), buffer.Append, token);
            work = null;
            ticker.Stop();
            SetRunning(false);
            dialog.Close();
            return;
        }
        catch (Exception failure) when (failure is Failure or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            error.Set(token.IsCancellationRequested ? "Interrotto. L’immagine potrebbe essere stata caricata solo in parte." : failure.Message);
        }
        ticker.Stop();
        output.Show(buffer.Snapshot());
        work = null;
        SetRunning(false);
    }
}

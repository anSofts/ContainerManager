using System.ComponentModel;
using System.Windows;
using ContainerManager.Core;

namespace ContainerManager;

/// <summary>
/// Turns an image archive or an exported file system into an image of the selected
/// engine; the caller then opens "Nuovo container" with it.
/// </summary>
public partial class ImporterWindow : Window
{
    private readonly string path;
    private readonly Scope scope;
    private readonly CancellationTokenSource analysis = new();
    private ImportPlan? plan;
    private CancellationTokenSource? work;

    /// <summary>The image made available, once the import succeeded.</summary>
    public LoadedImage? Result { get; private set; }

    public ImporterWindow(string path, Scope scope)
    {
        InitializeComponent();
        this.path = path;
        this.scope = scope;
        TargetText.Text = "Destinazione: " + scope.Title;
        FileText.Text = Path.GetFileName(path);
        FileText.ToolTip = path;
        Loaded += (_, _) => Analyze();
        Closing += OnClosing;
        Closed += (_, _) => analysis.Cancel();
    }

    private async void Analyze()
    {
        try
        {
            var result = await Backend.AnalyzeImportAsync(path, analysis.Token);
            plan = result;
            SummaryText.Text = result.Summary;
            SummaryText.Show(true);
            NestedText.Text = "Archivio interno: " + result.Nested;
            NestedText.Show(result.Nested is not null);
            ReferencePanel.Show(result.Kind == ImportKind.Filesystem);
            ReferenceBox.Text = Backend.SuggestedReference(path);
            StartButton.Content = result.Kind == ImportKind.Image ? "Carica e continua…" : "Importa e continua…";
            if (result.Kind == ImportKind.Compose) ShowError(Backend.ComposeUnsupported);
            else if (!scope.Engine.RunsContainers()) ShowError("Seleziona Docker o Podman: Kubernetes prende le immagini da un registro.");
            else if (scope.Context.Length == 0) ShowError("Nessun contesto disponibile per " + scope.Engine.Title() + ".");
            else StartButton.IsEnabled = true;
        }
        catch (Failure failure)
        {
            ShowError(failure.Message);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            Analyzing.Show(false);
        }
    }

    private void ShowError(string message)
    {
        ErrorBox.Text = message;
        ErrorBox.Show(message.Length > 0);
    }

    private void SetRunning(bool running)
    {
        CancelButton.Content = running ? "Interrompi" : "Annulla";
        StartButton.IsEnabled = !running && plan is not null;
        ReferenceBox.IsEnabled = !running;
        Busy.Show(running);
    }

    private async void OnStart(object sender, RoutedEventArgs e)
    {
        if (plan is null) return;
        ShowError("");
        OutputBox.Text = "";
        OutputBox.Show(true);
        var buffer = new LogBuffer(32_768);
        work = new CancellationTokenSource();
        var token = work.Token;
        SetRunning(true);
        var pump = Ui.Pump(buffer, OutputBox);
        try
        {
            Result = await Backend.PerformImportAsync(plan, scope, ReferenceBox.Text.Trim(), buffer.Append, token);
            work = null;
            Close();
            return;
        }
        catch (Exception error) when (error is Failure or OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            ShowError(token.IsCancellationRequested ? "Interrotto. L’immagine potrebbe essere stata caricata solo in parte." : error.Message);
        }
        finally
        {
            pump.Stop();
            Ui.ShowLog(OutputBox, buffer.Snapshot());
        }
        work = null;
        SetRunning(false);
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (work is { } running) running.Cancel();
        else Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (work is not null) e.Cancel = true;
    }
}

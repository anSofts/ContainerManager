using System.ComponentModel;
using System.Windows;
using ContainerManager.Core;
using Microsoft.Win32;

namespace ContainerManager;

/// <summary>
/// Edits ports, variables and volumes. For Docker the change is applied by a verified
/// re-creation with backup; for Podman the editor produces only the plan.
/// </summary>
public partial class EditorWindow : Window
{
    private readonly Resource item;
    private readonly Configuration config;
    private readonly Action refresh;
    private readonly Operations operations = Operations.Shared;
    private Change change = new();
    private bool finished;

    public EditorWindow(Resource item, Configuration config, Action refresh)
    {
        InitializeComponent();
        this.item = item;
        this.config = config;
        this.refresh = refresh;
        TargetText.Text = item.Id.Scope.Title + " › " + item.Name;
        Step1.Text = $"• Lo strato scrivibile viene copiato in un’immagine snapshot e nasce una copia ferma con il nome «{item.Name}».";
        Step2.Text = $"• L’originale resta fermo come «{item.Name}.cm-backup-…», con i suoi log, e si può ripristinare dalla sua scheda.";
        Step4.Text = $"• La copia usa l’immagine snapshot: l’immagine «{config.Image}» non è più collegata e un suo aggiornamento non verrà applicato.";
        var docker = item.Id.Scope.Engine == Engine.Docker;
        DockerSteps.Show(docker);
        PlanOnly.Show(!docker);
        LimitationText.Text = config.Limitation ?? "";
        LimitationText.Show(config.Limitation is not null);
        operations.Changed += Update;
        Closed += (_, _) => operations.Changed -= Update;
        Closing += OnClosing;
        Update();
    }

    private bool Active => operations.IsActive(item.Id);

    private void Update()
    {
        Buttons.IsEnabled = !Active;
        Busy.Show(Active);
        ApplyButton.IsEnabled = config.Limitation is null && !finished;
        BackButton.IsEnabled = !finished;
        var error = operations.Error(item.Id);
        ErrorText.Text = error ?? "";
        ErrorText.Show(error is not null);
    }

    private void ShowMessage(string text)
    {
        MessageText.Text = text;
        MessageText.Show(text.Length > 0);
    }

    private void ShowPreview(bool preview)
    {
        FormPanel.Show(!preview);
        PreviewPanel.Show(preview);
        PreviewButton.Show(!preview);
        SaveButton.Show(preview);
        BackButton.Show(preview);
        ApplyButton.Show(preview);
    }

    private void OnPreview(object sender, RoutedEventArgs e)
    {
        change = new Change
        {
            HostPort = HostPortBox.Text.Trim(),
            ContainerPort = ContainerPortBox.Text.Trim(),
            Variable = VariableBox.Text.Trim(),
            Value = ValueBox.Password,
            Volume = VolumeBox.Text.Trim(),
            Destination = DestinationBox.Text.Trim(),
        };
        try
        {
            change.Validate();
        }
        catch (Failure failure)
        {
            ShowMessage(failure.Message);
            return;
        }
        ShowMessage("");
        DifferenceList.ItemsSource = change.Differences(config);
        ShowPreview(true);
    }

    private void OnBack(object sender, RoutedEventArgs e) => ShowPreview(false);

    private void OnSavePlan(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = item.Name + "-modifiche.txt", Filter = "Testo|*.txt" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var lines = new[] { item.Id.Scope.Title, item.Name, item.Id.Uid }.Concat(change.Differences(config)).Append(config.Limitation ?? "");
            File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, lines));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowMessage(error.Message);
        }
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        var request = change;
        operations.Run(item, async () =>
        {
            var backup = await Backend.ApplyAsync(request, item, config);
            ShowMessage("Originale conservato come " + backup);
            finished = true;
        }, () =>
        {
            Update();
            if (finished) refresh();
        });
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // The re-creation renames containers: it must not be left half way.
        if (Active) e.Cancel = true;
    }
}

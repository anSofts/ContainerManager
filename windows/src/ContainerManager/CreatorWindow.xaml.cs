using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using ContainerManager.Core;
using Microsoft.Win32;

namespace ContainerManager;

public sealed class PortRow : Observable
{
    private string host = "", container = "";
    private bool udp;
    public string Host { get => host; set => Set(ref host, value); }
    public string Container { get => container; set => Set(ref container, value); }
    public bool Udp { get => udp; set => Set(ref udp, value); }
}

public sealed class VariableRow : Observable
{
    private string name = "";
    public string Name { get => name; set => Set(ref name, value); }
    /// <summary>Kept out of bindings: it lives only in the PasswordBox and here.</summary>
    public string Value { get; set; } = "";
}

public sealed class VolumeRow : Observable
{
    private string source = "", target = "";
    private bool readOnly;
    public string Source { get => source; set => Set(ref source, value); }
    public string Target { get => target; set => Set(ref target, value); }
    public bool ReadOnly { get => readOnly; set => Set(ref readOnly, value); }
}

/// <summary>Creates a container in the selected Docker context or Podman connection.</summary>
public partial class CreatorWindow : Window
{
    private readonly Scope scope;
    private readonly ObservableCollection<PortRow> ports = [];
    private readonly ObservableCollection<VariableRow> variables = [];
    private readonly ObservableCollection<VolumeRow> volumes = [];
    private CancellationTokenSource? work;

    /// <summary>Raised with the new container's ID once it exists.</summary>
    public event Action<string>? Created;

    public CreatorWindow(Scope scope, string note, NewContainer initial)
    {
        InitializeComponent();
        this.scope = scope;
        TargetText.Text = "Destinazione: " + scope.Title;
        NoteText.Text = note;
        NoteCard.Show(note.Length > 0);
        ImageBox.Text = initial.Image;
        NameBox.Text = initial.Name;
        CommandBox.Text = initial.Command;
        LocalOnlyBox.IsChecked = initial.LocalOnly;
        StartBox.IsChecked = initial.Start;
        PortRows.ItemsSource = ports;
        VariableRows.ItemsSource = variables;
        VolumeRows.ItemsSource = volumes;
        UpdateCreate();
        Loaded += (_, _) => ImageBox.Focus();
        Closing += OnClosing;
    }

    private bool Running => work is not null;

    private NewContainer Request() => new()
    {
        Image = ImageBox.Text,
        Name = NameBox.Text,
        Command = CommandBox.Text,
        LocalOnly = LocalOnlyBox.IsChecked == true,
        Start = StartBox.IsChecked == true,
        Ports = ports.Select(p => new NewContainer.Port { Host = p.Host.Trim(), Container = p.Container.Trim(), Udp = p.Udp }).ToList(),
        Variables = variables.Select(v => new NewContainer.Variable { Name = v.Name.Trim(), Value = v.Value }).ToList(),
        Volumes = volumes.Select(v => new NewContainer.Volume { Source = v.Source.Trim(), Target = v.Target.Trim(), ReadOnly = v.ReadOnly }).ToList(),
    };

    private void UpdateCreate()
    {
        CreateButton.IsEnabled = !Running && ImageBox.Text.Trim().Length > 0;
        CancelButton.Content = Running ? "Interrompi" : "Annulla";
        Form.IsEnabled = !Running;
        Busy.Show(Running);
    }

    private void OnImageChanged(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized && CreateButton is not null) UpdateCreate();
    }

    private void OnAddPort(object sender, RoutedEventArgs e) => ports.Add(new PortRow());

    private void OnAddVariable(object sender, RoutedEventArgs e) => variables.Add(new VariableRow());

    private void OnAddVolume(object sender, RoutedEventArgs e) => volumes.Add(new VolumeRow());

    private void OnRemoveRow(object sender, RoutedEventArgs e)
    {
        switch ((sender as FrameworkElement)?.Tag)
        {
            case PortRow port: ports.Remove(port); break;
            case VariableRow variable: variables.Remove(variable); break;
            case VolumeRow volume: volumes.Remove(volume); break;
        }
    }

    private void OnSecretChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox { DataContext: VariableRow row } box) row.Value = box.Password;
    }

    private void OnSecretLoaded(object sender, RoutedEventArgs e)
    {
        // Containers are recycled when rows are removed: show the row's own value.
        if (sender is PasswordBox { DataContext: VariableRow row } box && box.Password != row.Value) box.Password = row.Value;
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not VolumeRow row) return;
        var dialog = new OpenFolderDialog { Title = "Cartella da montare nel container" };
        if (dialog.ShowDialog(this) == true) row.Source = dialog.FolderName;
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (work is { } running) running.Cancel();
        else Close();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Closing would leave the engine half way: stop explicitly with "Interrompi".
        if (Running) e.Cancel = true;
    }

    private async void OnCreate(object sender, RoutedEventArgs e)
    {
        ErrorBox.Show(false);
        var request = Request();
        try
        {
            request.Validate();
        }
        catch (Failure failure)
        {
            ShowError(failure.Message);
            return;
        }
        OutputBox.Text = "";
        OutputBox.Show(true);
        var buffer = new LogBuffer(32_768);
        work = new CancellationTokenSource();
        var token = work.Token;
        UpdateCreate();
        var pump = Ui.Pump(buffer, OutputBox);
        const string stopped = "Interrotto. Se il container era già stato creato, comparirà nell’elenco dopo l’aggiornamento.";
        try
        {
            var id = await Backend.CreateAsync(request, scope, buffer.Append, token);
            work = null;
            Created?.Invoke(id);
            Close();
            return;
        }
        catch (OperationCanceledException)
        {
            ShowError(stopped);
        }
        catch (Exception error) when (error is Failure or IOException or UnauthorizedAccessException)
        {
            ShowError(token.IsCancellationRequested ? stopped : error.Message);
        }
        finally
        {
            pump.Stop();
            Ui.ShowLog(OutputBox, buffer.Snapshot());
        }
        work = null;
        UpdateCreate();
    }

    private void ShowError(string message)
    {
        ErrorBox.Text = message;
        ErrorBox.Show(true);
    }
}

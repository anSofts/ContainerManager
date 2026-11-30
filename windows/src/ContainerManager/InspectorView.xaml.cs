using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ContainerManager.Core;

namespace ContainerManager;

/// <summary>Detail of one resource: state and actions, configuration, logs.</summary>
public partial class InspectorView : UserControl
{
    private readonly Action refresh;
    private readonly Operations operations = Operations.Shared;
    private Configuration? details;
    private CancellationTokenSource? configLoad, logStream;
    private DispatcherTimer? logTimer;
    private bool closed;

    public Resource Item { get; private set; }

    /// <summary>Name before the edit, when this container is a backup left by the editor.</summary>
    private string? BackupOf => Item.Id.Scope.Engine == Engine.Docker ? Backend.BackupOriginal(Item.Name) : null;

    private Window? Owner => Window.GetWindow(this);

    public InspectorView(Resource item, Action refresh)
    {
        InitializeComponent();
        Item = item;
        this.refresh = refresh;
        operations.Changed += UpdateButtons;
        ContainerBox.ItemsSource = item.Containers;
        ContainerBox.SelectedIndex = item.Containers.Count > 0 ? 0 : -1;
        ContainerBox.Show(item.Containers.Count > 0);
        ContainerLabel.Show(item.Containers.Count > 0);
        DeploymentNote.Show(item.Id.Kind == "deployment");
        ReplicaBox.Text = item.Replicas.ToString();
        Fill();
        LoadConfiguration();
    }

    /// <summary>The list was reloaded: show the new state and read the configuration again.</summary>
    public void Update(Resource item)
    {
        var replicasChanged = item.Replicas != Item.Replicas;
        Item = item;
        if (replicasChanged) ReplicaBox.Text = item.Replicas.ToString();
        Fill();
        LoadConfiguration();
    }

    public void Close()
    {
        closed = true;
        operations.Changed -= UpdateButtons;
        configLoad?.Cancel();
        StopLogs();
    }

    private void Fill()
    {
        var scope = Item.Id.Scope;
        ScopeText.Text = scope.Title;
        NameText.Text = Item.Name;
        KindText.Text = Item.Id.Kind;
        StateText.Text = Item.State;
        ImageText.Text = Item.Image;
        UidText.Text = Item.Id.Uid;
        Actions.Show(scope.Engine.RunsContainers());
        ScalePanel.Show(Item.Id.Kind == "deployment");
        if (BackupOf is { } original)
        {
            BackupCard.Show(true);
            BackupTitle.Text = $"Backup creato dalla modifica di «{original}»";
            BackupText.Text = $"È il container originale prima della modifica. Condivide i volumi con «{original}»: non eseguirli insieme. " +
                              $"Per ripristinarlo, ferma prima «{original}», che verrà conservato come «{original}.cm-replaced-…».";
            RestoreButton.Content = $"Ripristina come «{original}»…";
        }
        else BackupCard.Show(false);
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (closed) return;
        var active = operations.IsActive(Item.Id);
        var running = Item.State == "running";
        Actions.IsEnabled = !active;
        StartButton.IsEnabled = !running;
        StopButton.IsEnabled = running;
        Busy.Show(active);
        RestoreButton.IsEnabled = !running && !active;
        ScaleButton.IsEnabled = !active && int.TryParse(ReplicaBox.Text, out var count) && count >= 0 && count != Item.Replicas;
        EditButton.IsEnabled = !active && details is not null;
        var error = operations.Error(Item.Id);
        ErrorText.Text = error ?? "";
        ErrorText.Show(error is not null);
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticeText.Show(text.Length > 0);
    }

    // MARK: actions

    private void Run(Func<Task> operation)
    {
        ShowNotice("");
        operations.Run(Item, operation, refresh);
    }

    private bool ConfirmBackupStart() =>
        BackupOf is not { } original || Ui.Confirm(Owner, "Avviare il backup?",
            $"«{Item.Name}» condivide i volumi con «{original}». Se entrambi sono in esecuzione, i dati sui volumi possono corrompersi.",
            "Avviare comunque");

    private void OnStart(object sender, RoutedEventArgs e)
    {
        if (!ConfirmBackupStart()) return;
        var item = Item;
        Run(() => Backend.ActAsync("start", item));
    }

    private void OnStop(object sender, RoutedEventArgs e)
    {
        var item = Item;
        Run(() => Backend.ActAsync("stop", item));
    }

    private void OnRestart(object sender, RoutedEventArgs e)
    {
        if (!ConfirmBackupStart()) return;
        var item = Item;
        Run(() => Backend.ActAsync("restart", item));
    }

    private void OnReplicaText(object sender, TextChangedEventArgs e)
    {
        if (IsInitialized && Item is not null) UpdateButtons();
    }

    private void OnScale(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(ReplicaBox.Text, out var count) || count < 0) return;
        var item = Item;
        if (!Ui.Confirm(Owner, "Modifica repliche", $"{item.Id.Scope.Title} › {item.Name} · {item.Replicas} → {count}", "Applicare")) return;
        Run(() => Backend.ScaleAsync(item, count));
    }

    private void OnRestore(object sender, RoutedEventArgs e)
    {
        if (BackupOf is not { } original) return;
        var item = Item;
        if (!Ui.Confirm(Owner, "Ripristinare il backup?",
                $"{item.Id.Scope.Title} › «{item.Name}» tornerà a chiamarsi «{original}». Entrambi i container devono essere fermi.", "Ripristinare"))
            return;
        Run(async () =>
        {
            var replaced = await Backend.RestoreBackupAsync(item);
            ShowNotice(replaced.Length == 0
                ? $"Ripristinato come «{original}»."
                : $"Ripristinato. Il container modificato è conservato come «{replaced}».");
        });
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (details is null) return;
        new EditorWindow(Item, details, refresh) { Owner = Owner }.ShowDialog();
    }

    // MARK: configuration

    private async void LoadConfiguration()
    {
        var token = (configLoad = Restart(configLoad)).Token;
        var item = Item;
        if (!item.Id.Scope.Engine.RunsContainers())
        {
            ConfigPanel.Show(false);
            EditButton.Show(false);
            KubePanel.Show(true);
            KubeContainers.Text = string.Join(", ", item.Containers);
            KubeImages.Text = item.Image;
            KubeReplicasLabel.Show(item.Id.Kind == "deployment");
            KubeReplicas.Show(item.Id.Kind == "deployment");
            KubeReplicas.Text = item.Replicas.ToString();
            return;
        }
        details = null;
        ConfigError.Show(false);
        ConfigBusy.Show(ConfigPanel.Visibility != Visibility.Visible);
        EditButton.Show(true);
        UpdateButtons();
        try
        {
            var result = await Backend.ConfigurationAsync(item, token);
            if (token.IsCancellationRequested) return;
            details = result;
            PortList.ItemsSource = Entries(result.Ports);
            VariableList.ItemsSource = Entries(result.Variables.Select(v => v + " = ••••"));
            MountList.ItemsSource = Entries(result.Mounts);
            ConfigPanel.Show(true);
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            ConfigPanel.Show(false);
            ConfigError.Text = failure.Message;
            ConfigError.Show(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        ConfigBusy.Show(false);
        UpdateButtons();
    }

    private static List<string> Entries(IEnumerable<string> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? ["Nessuno"] : list;
    }

    private static CancellationTokenSource Restart(CancellationTokenSource? previous)
    {
        previous?.Cancel();
        return new CancellationTokenSource();
    }

    // MARK: logs

    private bool LogTabVisible => Tabs.SelectedIndex == 2;

    private void OnTabChanged(object sender, SelectionChangedEventArgs e)
    {
        // Selection changes of the combo boxes inside the tabs bubble up here too.
        if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
        if (LogTabVisible && FollowBox.IsChecked == true) StartLogs();
        else StopLogs();
    }

    private void OnFollow(object sender, RoutedEventArgs e)
    {
        if (FollowBox.IsChecked == true && LogTabVisible) StartLogs();
        else StopLogs();
    }

    private void OnContainerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FollowBox.IsChecked == true && LogTabVisible) StartLogs();
    }

    private async void StartLogs()
    {
        StopLogs();
        if (closed) return;
        var token = (logStream = new CancellationTokenSource()).Token;
        var buffer = new LogBuffer();
        LogBox.Text = "";
        LogError.Show(false);
        var timer = logTimer = Ui.Pump(buffer, LogBox, 500);
        try
        {
            await Backend.LogsAsync(Item, ContainerBox.SelectedItem as string ?? "", buffer.Append, token);
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            LogError.Text = failure.Message;
            LogError.Show(true);
        }
        catch (OperationCanceledException)
        {
        }
        timer.Stop();
        if (!token.IsCancellationRequested) Ui.ShowLog(LogBox, buffer.Snapshot());
    }

    private void StopLogs()
    {
        logStream?.Cancel();
        logStream = null;
        logTimer?.Stop();
        logTimer = null;
    }
}

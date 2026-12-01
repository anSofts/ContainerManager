using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ContainerManager.Core;
using Microsoft.Win32;

namespace ContainerManager;

/// <summary>One row of the resource list.</summary>
public sealed class ResourceRow(Resource item)
{
    public Resource Item { get; } = item;
    public string Name => Item.Name;
    public string Detail => Item.Id.Kind + " · " + Item.State;

    public Brush Dot => Item.State.ToLowerInvariant() switch
    {
        "running" => Brush("SystemFillColorSuccessBrush", Color.FromRgb(0x0F, 0x7B, 0x0F)),
        "exited" or "stopped" or "dead" or "succeeded" => Brush("TextFillColorTertiaryBrush", Colors.Gray),
        "failed" => Brush("SystemFillColorCriticalBrush", Color.FromRgb(0xC4, 0x2B, 0x1C)),
        var state when state.Contains("pronte") => Item.Replicas > 0 && state.StartsWith(Item.Replicas + "/", StringComparison.Ordinal)
            ? Brush("SystemFillColorSuccessBrush", Color.FromRgb(0x0F, 0x7B, 0x0F))
            : Brush("SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00)),
        _ => Brush("SystemFillColorCautionBrush", Color.FromRgb(0x9D, 0x5D, 0x00)),
    };

    private static Brush Brush(string key, Color fallback) =>
        Application.Current.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
}

public partial class MainWindow : Window
{
    private Engine engine = Engine.Docker;
    private string context = "", space = "", error = "";
    private List<Resource> items = [];
    private ResourceId? selection;
    private bool loading, suppress;
    private CancellationTokenSource? discovery, namespaces, listing;
    /// <summary>ID or name of a container just created, selected once the list shows it.</summary>
    private string? pendingSelection;
    /// <summary>A file passed on the command line, added once the engine is known.</summary>
    private string? pendingFile;
    private InspectorView? inspector;

    private Scope Scope => new(engine, context, engine == Engine.Kubernetes ? space : "");
    private bool CanAdd => engine.RunsContainers() && context.Length > 0 && error.Length == 0;

    public MainWindow(string? file)
    {
        InitializeComponent();
        pendingFile = file;
        EngineBox.ItemsSource = Engines.All.Select(e => e.Title()).ToList();
        PreviewKeyDown += OnShortcut;
        DragOver += OnDragOver;
        DragLeave += (_, _) => DropOverlay.Show(false);
        Drop += OnDrop;
        Closed += (_, _) =>
        {
            inspector?.Close();
            Cli.StopStreams();
        };
        EngineBox.SelectedIndex = 0;
    }

    private static CancellationTokenSource Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source = new CancellationTokenSource();
        return source;
    }

    // MARK: engine, context, namespace

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (EngineBox.SelectedIndex < 0) return;
        engine = Engines.All[EngineBox.SelectedIndex];
        Discover();
    }

    private async void Discover()
    {
        var token = Restart(ref discovery).Token;
        namespaces?.Cancel();
        listing?.Cancel();
        context = ""; space = ""; items = []; selection = null; error = ""; loading = true;
        SetContexts([], null);
        Render(refreshed: true);
        try
        {
            var values = await Backend.ContextsAsync(engine, token);
            var current = await Backend.CurrentContextAsync(engine, token);
            if (token.IsCancellationRequested) return;
            if (values.Count == 0)
            {
                error = engine == Engine.Podman
                    ? "Nessuna connessione Podman configurata. Crea una macchina con «podman machine init»."
                    : "Nessun contesto configurato.";
                loading = false;
                Render(refreshed: true);
                return;
            }
            SetContexts(values, current is not null && values.Contains(current) ? current : values[0]);
            ContextSelected();
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            error = failure.Message;
            loading = false;
            Render(refreshed: true);
            OpenPendingFile();
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SetContexts(List<string> values, string? chosen)
    {
        suppress = true;
        ContextBox.ItemsSource = values;
        ContextBox.SelectedItem = chosen;
        suppress = false;
        context = chosen ?? "";
        ContextLabel.Text = engine == Engine.Podman ? "Connessione" : "Contesto";
        ContextPanel.Show(values.Count > 0);
    }

    private void OnContextChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppress || ContextBox.SelectedItem is not string chosen) return;
        context = chosen;
        ContextSelected();
    }

    private void ContextSelected()
    {
        namespaces?.Cancel();
        space = "";
        suppress = true;
        NamespaceBox.ItemsSource = null;
        suppress = false;
        NamespaceInput.Text = "";
        NamespaceHint.Text = "";
        NamespaceInput.Show(false);
        NamespaceHint.Show(false);
        NamespaceBox.Show(true);
        NamespacePanel.Show(engine == Engine.Kubernetes && context.Length > 0);
        if (engine == Engine.Kubernetes) LoadNamespaces();
        else Reload();
    }

    private async void LoadNamespaces()
    {
        var token = Restart(ref namespaces).Token;
        var cluster = context;
        listing?.Cancel();
        items = [];
        loading = true;
        Render(refreshed: true);
        try
        {
            var values = await Backend.NamespacesAsync(cluster, token);
            if (token.IsCancellationRequested) return;
            var chosen = values.Contains("default") ? "default" : values.FirstOrDefault() ?? "";
            suppress = true;
            NamespaceBox.ItemsSource = values;
            NamespaceBox.SelectedItem = chosen;
            suppress = false;
            space = chosen;
            Reload();
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            // Users without permission to list namespaces can still type one they can read.
            NamespaceBox.Show(false);
            NamespaceInput.Show(true);
            NamespaceHint.Text = failure.Message + " Inserisci un namespace accessibile.";
            NamespaceHint.Show(true);
            loading = false;
            Render(refreshed: true);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnNamespaceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppress || NamespaceBox.SelectedItem is not string chosen) return;
        space = chosen;
        Reload();
    }

    private void OnNamespaceInput(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        space = NamespaceInput.Text.Trim();
        Reload();
    }

    // MARK: list

    private async void Reload()
    {
        var token = Restart(ref listing).Token;
        var scope = Scope;
        if (scope.Context.Length == 0 || (engine == Engine.Kubernetes && space.Length == 0))
        {
            loading = false;
            Render(refreshed: false);
            return;
        }
        loading = true;
        Render(refreshed: false);
        try
        {
            var rows = await Backend.ListAsync(scope, token);
            if (token.IsCancellationRequested) return;
            items = rows;
            error = "";
            if (pendingSelection is { } wanted && rows.FirstOrDefault(r => r.Id.Uid == wanted || r.Name == wanted) is { } match)
            {
                selection = match.Id;
                pendingSelection = null;
            }
            else if (!rows.Any(r => r.Id == selection)) selection = rows.FirstOrDefault()?.Id;
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            items = [];
            error = failure.Message;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (token.IsCancellationRequested) return;
        loading = false;
        Render(refreshed: true);
        OpenPendingFile();
    }

    /// <summary>Shows the current state. <paramref name="refreshed"/> means the list was just reloaded.</summary>
    private void Render(bool refreshed)
    {
        var scope = Scope;
        var visible = items.Where(i => i.Id.Scope == scope).ToList();
        if (refreshed)
        {
            suppress = true;
            var rows = visible.Select(i => new ResourceRow(i)).ToList();
            ResourceList.ItemsSource = rows;
            ResourceList.SelectedItem = rows.FirstOrDefault(r => r.Item.Id == selection);
            suppress = false;
        }
        AddButton.IsEnabled = CanAdd;
        AddButton.ToolTip = engine == Engine.Kubernetes
            ? "Per Kubernetes crea le risorse con un manifest."
            : "Crea o aggiungi un container in " + scope.Title;
        ShowDetail(visible.FirstOrDefault(i => i.Id == selection), refreshed);
    }

    private void ShowDetail(Resource? item, bool refreshed)
    {
        if (item is null)
        {
            inspector?.Close();
            inspector = null;
            DetailHost.Content = null;
            Placeholder.Show(true);
            PlaceholderTitle.Text = error.Length == 0 ? (loading ? "Caricamento…" : "Nessuna risorsa selezionata") : "Ambiente non disponibile";
            PlaceholderText.Text = error.Length == 0 ? Scope.Title : error;
            return;
        }
        Placeholder.Show(false);
        if (inspector?.Item.Id == item.Id)
        {
            if (refreshed) inspector.Update(item);
            return;
        }
        inspector?.Close();
        inspector = new InspectorView(item, Reload);
        DetailHost.Content = inspector;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppress) return;
        selection = (ResourceList.SelectedItem as ResourceRow)?.Item.Id;
        ShowDetail(items.FirstOrDefault(i => i.Id == selection), refreshed: false);
    }

    // MARK: commands

    private void OnAddMenu(object sender, RoutedEventArgs e)
    {
        var menu = AddButton.ContextMenu!;
        menu.PlacementTarget = AddButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnCreate(object sender, RoutedEventArgs e) => OpenCreator();

    private void OnChooseFile(object sender, RoutedEventArgs e) => ChooseFile();

    private void OnRefresh(object sender, RoutedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (ContextBox.Items.Count == 0) Discover();
        else Reload();
    }

    private void OnSettings(object sender, RoutedEventArgs e)
    {
        new SettingsWindow { Owner = this }.ShowDialog();
        Discover();
    }

    private void OnShortcut(object sender, KeyEventArgs e)
    {
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.F5:
            case Key.R when control:
                Refresh();
                break;
            case Key.N when control:
                OpenCreator();
                break;
            case Key.O when control:
                ChooseFile();
                break;
            case Key.OemComma when control:
                OnSettings(this, e);
                break;
            case Key.D1 or Key.D2 or Key.D3 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 when control:
                EngineBox.SelectedIndex = e.Key is Key.D1 or Key.NumPad1 ? 0 : e.Key is Key.D2 or Key.NumPad2 ? 1 : 2;
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void OpenCreator(string image = "", string note = "")
    {
        if (!CanAdd) return;
        var creator = new CreatorWindow(Scope, note, new NewContainer { Image = image }) { Owner = this };
        creator.Created += id =>
        {
            pendingSelection = id;
            Reload();
        };
        creator.ShowDialog();
    }

    private void ChooseFile()
    {
        if (!CanAdd) return;
        var dialog = new OpenFileDialog
        {
            Title = "Scegli un archivio di immagine (docker save, OCI) o un file system esportato",
            Filter = "Archivi e progetti|*.tar;*.tar.gz;*.tgz;*.tar.bz2;*.tbz;*.tbz2;*.tar.xz;*.txz;*.zip;*.yml;*.yaml|Tutti i file|*.*",
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) == true) OpenImport(dialog.FileName);
    }

    private void OpenImport(string path)
    {
        var importer = new ImporterWindow(path, Scope) { Owner = this };
        importer.ShowDialog();
        if (importer.Result is not { } image) return;
        Reload();
        OpenCreator(image.Reference ?? "", image.NeedsCommand
            ? "Il file system importato non ha un comando predefinito: indicane uno, per esempio /bin/sh -c \"sleep infinity\"."
            : "");
    }

    private void OpenPendingFile()
    {
        if (pendingFile is not { } file) return;
        pendingFile = null;
        Dispatcher.BeginInvoke(() => OpenImport(file));
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var files = e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = files ? DragDropEffects.Copy : DragDropEffects.None;
        DropText.Text = CanAdd ? "Rilascia per aggiungere un container in " + Scope.Title : "Seleziona prima Docker o Podman e un contesto disponibile";
        DropOverlay.Show(files);
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Show(false);
        if (!CanAdd || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files) return;
        // Leave the drag-and-drop loop before opening a modal window.
        Dispatcher.BeginInvoke(() => OpenImport(files[0]));
    }
}

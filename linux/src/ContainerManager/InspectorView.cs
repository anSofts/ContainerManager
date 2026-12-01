using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>Detail of one resource: state and actions, configuration, logs.</summary>
internal sealed class InspectorView
{
    private readonly System.Action refresh;
    private readonly Operations operations = Operations.Shared;
    private readonly Adw.ViewStack stack = Adw.ViewStack.New();
    private readonly Box statePage = Ui.VBox(18);
    private readonly Box configPage = Ui.VBox(18);
    private readonly Label notice = Ui.Text("");
    private readonly Label errorLabel = Ui.ErrorLabel();
    private readonly LogPane log = new();
    private readonly Label logError = Ui.ErrorLabel();
    private readonly CheckButton follow = CheckButton.NewWithLabel("Segui log");
    private readonly DropDown containerBox;
    private readonly List<Widget> actionButtons = [];
    private Button? startButton, stopButton, restartButton, restoreButton, editButton;
    private Adw.EntryRow? replicas;
    private Spinner? busy;
    private Configuration? details;
    private CancellationTokenSource? configLoad, logStream;
    private Ticker? logTicker;
    private bool closed;

    public Resource Item { get; private set; }
    public Widget Widget { get; }

    /// <summary>Name before the edit, when this container is a backup left by the editor.</summary>
    private string? BackupOf => Item.Id.Scope.Engine == Engine.Docker ? Backend.BackupOriginal(Item.Name) : null;

    public InspectorView(Resource item, System.Action refresh)
    {
        Item = item;
        this.refresh = refresh;
        containerBox = DropDown.NewFromStrings(item.Containers.ToArray());

        stack.AddTitledWithIcon(Scrolled(statePage), "state", "Stato", "dialog-information-symbolic");
        stack.AddTitledWithIcon(Scrolled(configPage), "config", "Configurazione", "emblem-system-symbolic");
        stack.AddTitledWithIcon(LogPage(), "log", "Log", "utilities-terminal-symbolic");
        stack.SetVexpand(true);
        stack.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "visible-child") UpdateLogs();
        };
        var switcher = Adw.ViewSwitcher.New();
        switcher.SetStack(stack);
        switcher.SetPolicy(Adw.ViewSwitcherPolicy.Wide);
        switcher.SetHalign(Align.Center);

        var root = Ui.VBox(12);
        root.Append(switcher);
        root.Append(stack);
        root.Append(notice);
        root.Append(errorLabel);
        notice.SetSelectable(true);
        notice.SetVisible(false);
        root.Margins(12, 24);
        root.SetVexpand(true);
        Widget = root;

        operations.Changed += UpdateButtons;
        FillState();
        LoadConfiguration();
    }

    private static ScrolledWindow Scrolled(Widget child)
    {
        var clamp = Adw.Clamp.New();
        clamp.SetMaximumSize(760);
        clamp.SetChild(child);
        var scroll = ScrolledWindow.New();
        scroll.SetChild(clamp);
        scroll.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        scroll.SetVexpand(true);
        return scroll;
    }

    /// <summary>The list was reloaded: show the new state and read the configuration again.</summary>
    public void Update(Resource item)
    {
        Item = item;
        FillState();
        LoadConfiguration();
    }

    /// <summary>Shows a tab ("state", "config", "log"), optionally following the logs.</summary>
    public void ShowTab(string name, bool followLogs = false)
    {
        stack.SetVisibleChildName(name);
        follow.SetActive(followLogs);
    }

    public void Close()
    {
        closed = true;
        operations.Changed -= UpdateButtons;
        configLoad?.Cancel();
        StopLogs();
    }

    private static void Clear(Box box)
    {
        while (box.GetFirstChild() is { } child) box.Remove(child);
    }

    // MARK: state

    private void FillState()
    {
        Clear(statePage);
        actionButtons.Clear();
        var info = Adw.PreferencesGroup.New();
        info.Add(Ui.Detail("Tipo", Item.Id.Kind));
        info.Add(Ui.Detail("Stato", Item.State));
        info.Add(Ui.Detail("Immagine", Item.Image));
        info.Add(Ui.Detail("Identificatore", Item.Id.Uid));
        statePage.Append(info);

        if (BackupOf is { } original)
        {
            var backup = Adw.PreferencesGroup.New();
            backup.SetTitle($"Backup creato dalla modifica di «{original}»");
            backup.SetDescription(GLib.Markup.EscapeText(
                $"È il container originale prima della modifica. Condivide i volumi con «{original}»: non eseguirli insieme. " +
                $"Per ripristinarlo, ferma prima «{original}», che verrà conservato come «{original}.cm-replaced-…»."));
            restoreButton = Ui.Button($"Ripristina come «{original}»…", Restore, "pill");
            restoreButton.SetHalign(Align.Start);
            backup.Add(restoreButton);
            statePage.Append(backup);
        }
        else restoreButton = null;

        var actions = Ui.HBox(8);
        busy = Spinner.New();
        if (Item.Id.Scope.Engine.RunsContainers())
        {
            startButton = Ui.Button("Avvia", () => Act("start"), "pill", "suggested-action");
            stopButton = Ui.Button("Ferma", () => Act("stop"), "pill");
            restartButton = Ui.Button("Riavvia", () => Act("restart"), "pill");
            actions.Append(startButton);
            actions.Append(stopButton);
            actions.Append(restartButton);
            actionButtons.AddRange([startButton, stopButton, restartButton]);
            replicas = null;
        }
        else if (Item.Id.Kind == "deployment")
        {
            var group = Adw.PreferencesGroup.New();
            replicas = Adw.EntryRow.New();
            replicas.SetTitle("Repliche");
            replicas.SetText(Item.Replicas.ToString());
            replicas.SetShowApplyButton(true);
            replicas.SetInputPurpose(InputPurpose.Digits);
            replicas.OnApply += (_, _) => Scale();
            group.Add(replicas);
            group.SetDescription("Scrivi il nuovo numero e conferma con il pulsante di applicazione.");
            statePage.Append(group);
            actionButtons.Add(replicas);
        }
        actions.Append(busy);
        statePage.Append(actions);
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (closed) return;
        var active = operations.IsActive(Item.Id);
        var running = Item.State == "running";
        foreach (var widget in actionButtons) widget.SetSensitive(!active);
        startButton?.SetSensitive(!active && !running);
        stopButton?.SetSensitive(!active && running);
        restoreButton?.SetSensitive(!active && !running);
        editButton?.SetSensitive(!active && details is not null);
        busy?.SetSpinning(active);
        busy?.SetVisible(active);
        errorLabel.Set(operations.Error(Item.Id) ?? "");
    }

    private void ShowNotice(string text) => notice.Set(text);

    private void Run(Func<Task> operation)
    {
        ShowNotice("");
        operations.Run(Item, operation, refresh);
    }

    private async Task<bool> ConfirmBackupStart() =>
        BackupOf is not { } original || await Ui.Confirm(Widget, "Avviare il backup?",
            $"«{Item.Name}» condivide i volumi con «{original}». Se entrambi sono in esecuzione, i dati sui volumi possono corrompersi.",
            "Avvia comunque", destructive: true);

    private async void Act(string action)
    {
        if (action != "stop" && !await ConfirmBackupStart()) return;
        var item = Item;
        Run(() => Backend.ActAsync(action, item));
    }

    private async void Scale()
    {
        if (replicas is null || !int.TryParse(replicas.GetText().Trim(), out var count) || count < 0)
        {
            errorLabel.Set("Numero di repliche non valido.");
            return;
        }
        if (count == Item.Replicas) return;
        var item = Item;
        if (!await Ui.Confirm(Widget, "Modifica repliche", $"{item.Id.Scope.Title} › {item.Name} · {item.Replicas} → {count}", "Applica")) return;
        Run(() => Backend.ScaleAsync(item, count));
    }

    private async void Restore()
    {
        if (BackupOf is not { } original) return;
        var item = Item;
        if (!await Ui.Confirm(Widget, "Ripristinare il backup?",
                $"{item.Id.Scope.Title} › «{item.Name}» tornerà a chiamarsi «{original}». Entrambi i container devono essere fermi.", "Ripristina"))
            return;
        Run(async () =>
        {
            var replaced = await Backend.RestoreBackupAsync(item);
            ShowNotice(replaced.Length == 0
                ? $"Ripristinato come «{original}»."
                : $"Ripristinato. Il container modificato è conservato come «{replaced}».");
        });
    }

    // MARK: configuration

    private async void LoadConfiguration()
    {
        configLoad?.Cancel();
        var source = configLoad = new CancellationTokenSource();
        var token = source.Token;
        var item = Item;
        if (!item.Id.Scope.Engine.RunsContainers())
        {
            Clear(configPage);
            var group = Adw.PreferencesGroup.New();
            group.Add(Ui.Detail("Container", string.Join(", ", item.Containers)));
            group.Add(Ui.Detail("Immagini", item.Image));
            if (item.Id.Kind == "deployment") group.Add(Ui.Detail("Repliche desiderate", item.Replicas.ToString()));
            configPage.Append(group);
            return;
        }
        details = null;
        UpdateButtons();
        if (configPage.GetFirstChild() is null)
        {
            var spinner = Spinner.New();
            spinner.SetSpinning(true);
            spinner.SetHalign(Align.Start);
            configPage.Append(spinner);
        }
        try
        {
            var result = await Backend.ConfigurationAsync(item, token);
            if (token.IsCancellationRequested || closed) return;
            details = result;
            Clear(configPage);
            configPage.Append(Ui.List("Porte pubblicate", result.Ports));
            configPage.Append(Ui.List("Ambiente", result.Variables.Select(v => v + " = ••••")));
            configPage.Append(Ui.List("Volumi e mount", result.Mounts));
            editButton = Ui.Button("Modifica…", Edit, "pill");
            editButton.SetHalign(Align.Start);
            configPage.Append(editButton);
        }
        catch (Failure failure) when (!token.IsCancellationRequested && !closed)
        {
            Clear(configPage);
            var label = Ui.ErrorLabel();
            label.Set(failure.Message);
            configPage.Append(label);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        UpdateButtons();
    }

    private void Edit()
    {
        if (details is null) return;
        new EditorDialog(Item, details, refresh).Present(Widget);
    }

    // MARK: logs

    private Widget LogPage()
    {
        var bar = Ui.HBox(12);
        if (Item.Containers.Count > 0)
        {
            bar.Append(Label.New("Container"));
            containerBox.OnNotify += (_, e) =>
            {
                if (e.Pspec.GetName() == "selected") UpdateLogs();
            };
            bar.Append(containerBox);
        }
        follow.OnToggled += (_, _) => UpdateLogs();
        bar.Append(follow);
        var page = Ui.VBox(10);
        page.Append(bar);
        if (Item.Id.Kind == "deployment")
            page.Append(Ui.Text("Log di un solo pod del deployment, scelto da kubectl. Per un pod preciso selezionalo nell’elenco.", "caption", "dim-label"));
        page.Append(logError);
        page.Append(log.Widget);
        page.SetMarginTop(6);
        return page;
    }

    /// <summary>Streams only while "Segui log" is on and the Log tab is visible.</summary>
    private void UpdateLogs()
    {
        if (follow.GetActive() && stack.GetVisibleChildName() == "log") StartLogs();
        else StopLogs();
    }

    private async void StartLogs()
    {
        StopLogs();
        if (closed) return;
        var source = logStream = new CancellationTokenSource();
        var token = source.Token;
        var buffer = new LogBuffer();
        log.Clear();
        logError.Set("");
        var ticker = logTicker = log.Follow(buffer, 500);
        var container = Item.Containers.Count > 0 ? Item.Containers[(int)Math.Min(containerBox.GetSelected(), (uint)(Item.Containers.Count - 1))] : "";
        try
        {
            await Backend.LogsAsync(Item, container, buffer.Append, token);
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            logError.Set(failure.Message);
        }
        catch (OperationCanceledException)
        {
        }
        ticker.Stop();
        if (!token.IsCancellationRequested && !closed) log.Show(buffer.Snapshot());
    }

    private void StopLogs()
    {
        logStream?.Cancel();
        logStream = null;
        logTicker?.Stop();
        logTicker = null;
    }
}

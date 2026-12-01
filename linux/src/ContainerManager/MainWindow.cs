using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>Main window: engine, context and resources on the left, the selected resource on the right.</summary>
internal sealed class MainWindow
{
    private readonly Adw.ApplicationWindow window;
    private readonly Adw.ComboRow engineRow = Adw.ComboRow.New();
    private readonly Adw.ComboRow contextRow = Adw.ComboRow.New();
    private readonly Adw.ComboRow namespaceRow = Adw.ComboRow.New();
    private readonly Adw.EntryRow namespaceEntry = Adw.EntryRow.New();
    private readonly Label namespaceHint = Ui.Text("", "caption", "dim-label");
    private readonly Adw.PreferencesGroup namespaceGroup = Adw.PreferencesGroup.New();
    private readonly ListBox resourceList = ListBox.New();
    private readonly Box detail = Ui.VBox(0);
    private readonly Adw.StatusPage placeholder = Adw.StatusPage.New();
    private readonly Adw.WindowTitle title = Adw.WindowTitle.New("ContainerManager", "");
    private readonly MenuButton addButton = MenuButton.New();
    private readonly Adw.ToastOverlay toasts = Adw.ToastOverlay.New();
    private readonly Gio.SimpleAction createAction = Gio.SimpleAction.New("create", null);
    private readonly Gio.SimpleAction importAction = Gio.SimpleAction.New("import", null);
    private readonly List<(ListBoxRow Row, Resource Item)> rows = [];

    private Engine engine = Engine.Docker;
    private List<string> contexts = [], namespaces = [];
    private string context = "", space = "", error = "";
    private List<Resource> items = [];
    private ResourceId? selection;
    private bool loading, suppress;
    private CancellationTokenSource? discovery, namespaceLoad, listing;
    /// <summary>ID or name of a container just created, selected once the list shows it.</summary>
    private string? pendingSelection;
    /// <summary>A file opened before the engine was known, added once it is.</summary>
    private string? pendingFile;
    private InspectorView? inspector;

    private Scope Scope => new(engine, context, engine == Engine.Kubernetes ? space : "");
    private bool CanAdd => engine.RunsContainers() && context.Length > 0 && error.Length == 0;

    public MainWindow(Adw.Application app)
    {
        window = Adw.ApplicationWindow.New(app);
        window.SetTitle("ContainerManager");
        window.SetIconName(Program.AppId);
        window.SetDefaultSize(1040, 680);
        window.SetSizeRequest(360, 420);

        var split = Adw.NavigationSplitView.New();
        split.SetSidebar(Adw.NavigationPage.New(Sidebar(), "ContainerManager"));
        split.SetContent(Adw.NavigationPage.New(Content(), "Dettaglio"));
        split.SetMinSidebarWidth(290);
        split.SetMaxSidebarWidth(360);
        toasts.SetChild(split);
        window.SetContent(toasts);

        AddActions(app);
        AddDropTarget();
        window.OnCloseRequest += (_, _) =>
        {
            inspector?.Close();
            Cli.StopStreams();
            return false;
        };

        suppress = true;
        engineRow.SetModel(StringList.New(Engines.All.Select(e => e.Title()).ToArray()));
        engineRow.SetSelected(0);
        suppress = false;
        Discover();
    }

    public void Present() => window.Present();

    // MARK: layout

    private Widget Sidebar()
    {
        var header = Adw.HeaderBar.New();
        addButton.SetIconName("list-add-symbolic");
        addButton.SetTooltipText("Nuovo container");
        var menu = Gio.Menu.New();
        menu.Append("Crea container…", "win.create");
        menu.Append("Aggiungi container da file…", "win.import");
        addButton.SetMenuModel(menu);
        header.PackStart(addButton);

        var primary = MenuButton.New();
        primary.SetIconName("open-menu-symbolic");
        primary.SetTooltipText("Menu principale");
        primary.SetPrimary(true);
        var main = Gio.Menu.New();
        main.Append("Impostazioni", "win.settings");
        main.Append("Informazioni su ContainerManager", "win.about");
        primary.SetMenuModel(main);
        header.PackEnd(primary);

        var scope = Adw.PreferencesGroup.New();
        engineRow.SetTitle("Motore");
        engineRow.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || suppress) return;
            engine = Engines.All[(int)engineRow.GetSelected()];
            Discover();
        };
        contextRow.SetTitle("Contesto");
        contextRow.SetVisible(false);
        contextRow.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || suppress) return;
            var index = (int)contextRow.GetSelected();
            if (index < 0 || index >= contexts.Count) return;
            context = contexts[index];
            ContextSelected();
        };
        scope.Add(engineRow);
        scope.Add(contextRow);

        namespaceRow.SetTitle("Namespace");
        namespaceRow.SetEnableSearch(true);
        namespaceRow.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected" || suppress) return;
            var index = (int)namespaceRow.GetSelected();
            if (index < 0 || index >= namespaces.Count) return;
            space = namespaces[index];
            Reload();
        };
        namespaceEntry.SetTitle("Nome namespace");
        namespaceEntry.SetShowApplyButton(true);
        namespaceEntry.OnApply += (_, _) =>
        {
            space = namespaceEntry.GetText().Trim();
            Reload();
        };
        namespaceGroup.Add(namespaceRow);
        namespaceGroup.Add(namespaceEntry);
        namespaceGroup.SetVisible(false);
        namespaceHint.SetVisible(false);

        resourceList.AddCssClass("navigation-sidebar");
        resourceList.SetSelectionMode(SelectionMode.Single);
        resourceList.OnRowSelected += (_, e) =>
        {
            if (suppress) return;
            selection = rows.FirstOrDefault(r => r.Row == e.Row).Item?.Id;
            ShowDetail(items.FirstOrDefault(i => i.Id == selection), refreshed: false);
        };
        var listTitle = Ui.Text("Risorse", "heading");
        listTitle.Margins(0, 18);
        listTitle.SetMarginTop(12);
        listTitle.SetMarginBottom(6);

        var body = Ui.VBox(12);
        body.Append(scope.Margins(0, 12));
        body.Append(namespaceGroup.Margins(0, 12));
        body.Append(namespaceHint.Margins(0, 18));
        body.Append(listTitle);
        body.Append(resourceList);
        body.SetMarginTop(6);
        var scroll = ScrolledWindow.New();
        scroll.SetChild(body);
        scroll.SetVexpand(true);
        scroll.SetPolicy(PolicyType.Never, PolicyType.Automatic);

        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(scroll);
        return view;
    }

    private Widget Content()
    {
        var header = Adw.HeaderBar.New();
        header.SetTitleWidget(title);
        header.PackStart(Ui.IconButton("view-refresh-symbolic", "Aggiorna (F5)", Refresh));
        placeholder.SetIconName("package-x-generic-symbolic");
        detail.SetVexpand(true);
        detail.SetHexpand(true);
        detail.Append(placeholder);
        placeholder.SetVexpand(true);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(detail);
        return view;
    }

    private void AddActions(Adw.Application app)
    {
        void Add(string name, string[] accels, System.Action run)
        {
            var action = Gio.SimpleAction.New(name, null);
            action.OnActivate += (_, _) => run();
            window.AddAction(action);
            if (accels.Length > 0) app.SetAccelsForAction("win." + name, accels);
        }
        Add("refresh", ["<Control>r", "F5"], Refresh);
        Add("settings", ["<Control>comma"], OpenSettings);
        Add("about", [], ShowAbout);
        for (var i = 0; i < Engines.All.Count; i++)
        {
            var index = (uint)i;
            Add("engine-" + (i + 1), [$"<Control>{i + 1}"], () => engineRow.SetSelected(index));
        }
        createAction.OnActivate += (_, _) => OpenCreator();
        importAction.OnActivate += (_, _) => ChooseFile();
        window.AddAction(createAction);
        window.AddAction(importAction);
        app.SetAccelsForAction("win.create", ["<Control>n"]);
        app.SetAccelsForAction("win.import", ["<Control>o"]);
    }

    private void AddDropTarget()
    {
        var target = DropTarget.New(Gio.FileHelper.GetGType(), Gdk.DragAction.Copy);
        target.OnDrop += (_, e) =>
        {
            if (!CanAdd || e.Value.GetObject() is not Gio.File file || file.GetPath() is not { } path) return false;
            // Leave the drop handler before opening a dialog.
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () =>
            {
                OpenFile(path);
                return false;
            });
            return true;
        };
        window.AddController(target);
    }

    // MARK: engine, context, namespace

    private static CancellationTokenSource Restart(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source = new CancellationTokenSource();
        return source;
    }

    private async void Discover()
    {
        var token = Restart(ref discovery).Token;
        namespaceLoad?.Cancel();
        listing?.Cancel();
        context = ""; space = ""; items = []; selection = null; error = ""; loading = true;
        SetContexts([], null);
        namespaceGroup.SetVisible(false);
        namespaceHint.SetVisible(false);
        Render(refreshed: true);
        try
        {
            var values = await Backend.ContextsAsync(engine, token);
            var current = await Backend.CurrentContextAsync(engine, token);
            if (token.IsCancellationRequested) return;
            if (values.Count == 0)
            {
                error = engine == Engine.Podman ? "Nessuna connessione Podman configurata." : "Nessun contesto configurato.";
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
        contexts = values;
        suppress = true;
        contextRow.SetModel(StringList.New(values.ToArray()));
        if (chosen is not null) contextRow.SetSelected((uint)values.IndexOf(chosen));
        suppress = false;
        context = chosen ?? "";
        contextRow.SetTitle(engine == Engine.Podman ? "Connessione" : "Contesto");
        contextRow.SetVisible(values.Count > 0);
    }

    private void ContextSelected()
    {
        namespaceLoad?.Cancel();
        space = "";
        namespaces = [];
        suppress = true;
        namespaceRow.SetModel(StringList.New([]));
        suppress = false;
        namespaceEntry.SetText("");
        namespaceEntry.SetVisible(false);
        namespaceRow.SetVisible(true);
        namespaceHint.Set("");
        namespaceGroup.SetVisible(engine == Engine.Kubernetes && context.Length > 0);
        if (engine == Engine.Kubernetes) LoadNamespaces();
        else Reload();
    }

    private async void LoadNamespaces()
    {
        var token = Restart(ref namespaceLoad).Token;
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
            namespaces = values;
            suppress = true;
            namespaceRow.SetModel(StringList.New(values.ToArray()));
            if (chosen.Length > 0) namespaceRow.SetSelected((uint)values.IndexOf(chosen));
            suppress = false;
            space = chosen;
            Reload();
        }
        catch (Failure failure) when (!token.IsCancellationRequested)
        {
            // Users without permission to list namespaces can still type one they can read.
            namespaceRow.SetVisible(false);
            namespaceEntry.SetVisible(true);
            namespaceHint.Set(failure.Message + " Inserisci un namespace accessibile.");
            loading = false;
            Render(refreshed: true);
        }
        catch (OperationCanceledException)
        {
        }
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
            var result = await Backend.ListAsync(scope, token);
            if (token.IsCancellationRequested) return;
            items = result;
            error = "";
            if (pendingSelection is { } wanted && result.FirstOrDefault(r => r.Id.Uid == wanted || r.Name == wanted) is { } match)
            {
                selection = match.Id;
                pendingSelection = null;
            }
            else if (!result.Any(r => r.Id == selection)) selection = result.FirstOrDefault()?.Id;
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

    private static string DotClass(Resource item)
    {
        var state = item.State.ToLowerInvariant();
        if (state == "running" || (state.Contains("pronte") && item.Replicas > 0 && state.StartsWith(item.Replicas + "/", StringComparison.Ordinal)))
            return "success";
        if (state is "exited" or "stopped" or "dead" or "succeeded") return "dim-label";
        return state == "failed" ? "error" : "warning";
    }

    /// <summary>Shows the current state. <paramref name="refreshed"/> means the list was just reloaded.</summary>
    private void Render(bool refreshed)
    {
        var scope = Scope;
        var visible = items.Where(i => i.Id.Scope == scope).ToList();
        if (refreshed)
        {
            suppress = true;
            resourceList.RemoveAll();
            rows.Clear();
            foreach (var item in visible)
            {
                var dot = Label.New("●");
                dot.AddCssClass(DotClass(item));
                dot.SetValign(Align.Center);
                var name = Ui.Text(item.Name);
                name.SetWrap(false);
                name.SetEllipsize(Pango.EllipsizeMode.End);
                var detailText = Ui.Text(item.Id.Kind + " · " + item.State, "caption", "dim-label");
                detailText.SetWrap(false);
                detailText.SetEllipsize(Pango.EllipsizeMode.End);
                var texts = Ui.VBox(2);
                texts.Append(name);
                texts.Append(detailText);
                var line = Ui.HBox(10);
                line.Append(dot);
                line.Append(texts);
                var row = ListBoxRow.New();
                row.SetChild(line.Margins(4, 2));
                row.SetTooltipText(item.Name);
                resourceList.Append(row);
                rows.Add((row, item));
            }
            var selected = rows.FirstOrDefault(r => r.Item.Id == selection).Row;
            if (selected is not null) resourceList.SelectRow(selected);
            suppress = false;
        }
        addButton.SetSensitive(CanAdd);
        createAction.SetEnabled(CanAdd);
        importAction.SetEnabled(CanAdd);
        ShowDetail(visible.FirstOrDefault(i => i.Id == selection), refreshed);
    }

    private void ShowDetail(Resource? item, bool refreshed)
    {
        if (item is null)
        {
            inspector?.Close();
            if (inspector is not null) detail.Remove(inspector.Widget);
            inspector = null;
            placeholder.SetVisible(true);
            placeholder.SetTitle(error.Length == 0 ? (loading ? "Caricamento…" : "Nessuna risorsa selezionata") : "Ambiente non disponibile");
            placeholder.SetDescription(GLib.Markup.EscapeText(error.Length == 0 ? Scope.Title : error));
            title.SetTitle("ContainerManager");
            title.SetSubtitle(Scope.Title);
            return;
        }
        placeholder.SetVisible(false);
        title.SetTitle(item.Name);
        title.SetSubtitle(item.Id.Scope.Title);
        if (inspector?.Item.Id == item.Id)
        {
            if (refreshed) inspector.Update(item);
            return;
        }
        if (inspector is not null)
        {
            inspector.Close();
            detail.Remove(inspector.Widget);
        }
        inspector = new InspectorView(item, Reload);
        detail.Append(inspector.Widget);
    }

    // MARK: commands

    private void Refresh()
    {
        if (contexts.Count == 0) Discover();
        else Reload();
    }

    private void OpenSettings() => new SettingsDialog(Discover).Present(window);

    private void ShowAbout()
    {
        var about = Adw.AboutDialog.New();
        about.SetApplicationName("ContainerManager");
        about.SetApplicationIcon(Program.AppId);
        about.SetVersion(typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "");
        about.SetDeveloperName("anSofts");
        about.SetWebsite("https://github.com/anSofts/ContainerManager");
        about.SetLicenseType(License.Apache20);
        about.SetComments("Container Docker e Podman e risorse Kubernetes, tramite le CLI ufficiali.\n\n" +
                          "Nato come fork di Podman Desktop (Apache-2.0); parte della logica di dominio è adattata da Podman Desktop.");
        about.Present(window);
    }

    private void OpenCreator(string image = "", string note = "")
    {
        if (!CanAdd) return;
        new CreatorDialog(Scope, note, new NewContainer { Image = image }, id =>
        {
            pendingSelection = id;
            Reload();
        }).Present(window);
    }

    private async void ChooseFile()
    {
        if (!CanAdd) return;
        var dialog = FileDialog.New();
        dialog.SetTitle("Scegli un archivio di immagine (docker save, OCI) o un file system esportato");
        var filter = FileFilter.New();
        filter.SetName("Archivi e progetti");
        foreach (var pattern in new[] { "*.tar", "*.tar.gz", "*.tgz", "*.tar.bz2", "*.tbz", "*.tbz2", "*.tar.xz", "*.txz", "*.zip", "*.yml", "*.yaml" })
            filter.AddPattern(pattern);
        var all = FileFilter.New();
        all.SetName("Tutti i file");
        all.AddPattern("*");
        var filters = Gio.ListStore.New(FileFilter.GetGType());
        filters.Append(filter);
        filters.Append(all);
        dialog.SetFilters(filters);
        try
        {
            var file = await dialog.OpenAsync(window);
            if (file?.GetPath() is { } path) OpenFile(path);
        }
        catch (GLib.GException)
        {
            // Dismissed by the user.
        }
    }

    /// <summary>Adds a container from a file: opens the importer, then "Nuovo container".</summary>
    public void OpenFile(string path)
    {
        if (loading && contexts.Count == 0 && error.Length == 0)
        {
            // The engine is still being discovered: add the file once it is known.
            pendingFile = path;
            return;
        }
        new ImporterDialog(path, Scope, image =>
        {
            Reload();
            OpenCreator(image.Reference ?? "", image.NeedsCommand
                ? "Il file system importato non ha un comando predefinito: indicane uno, per esempio /bin/sh -c \"sleep infinity\"."
                : "");
        }).Present(window);
    }

    private void OpenPendingFile()
    {
        if (pendingFile is not { } file) return;
        pendingFile = null;
        OpenFile(file);
    }

    public void Toast(string message) => toasts.AddToast(Adw.Toast.New(GLib.Markup.EscapeText(message)));

    /// <summary>
    /// Saves a PNG of this window (with any dialog on it) after a delay. Used for
    /// documentation screenshots and by CI, through CONTAINERMANAGER_SNAPSHOT.
    /// </summary>
    public void SnapshotAfter(string path, uint milliseconds)
    {
        GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT, milliseconds, () =>
        {
            Snapshot(path);
            return false;
        });
    }

    /// <summary>Saves a PNG of this window, with any dialog presented on it.</summary>
    public bool Snapshot(string path)
    {
        var paintable = WidgetPaintable.New(window);
        var snapshot = Gtk.Snapshot.New();
        paintable.Snapshot(snapshot, window.GetWidth(), window.GetHeight());
        if (snapshot.ToNode() is not { } node || window.GetRenderer() is not { } renderer) return false;
        return renderer.RenderTexture(node, null).SaveToPng(path);
    }

    public Widget Root => window;

    /// <summary>The detail view of the selected resource, if any.</summary>
    internal InspectorView? Inspector => inspector;
}

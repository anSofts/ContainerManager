using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>Creates a container in the selected Docker context or Podman connection.</summary>
internal sealed class CreatorDialog
{
    private sealed record PortLine(ListBoxRow Row, Entry Host, Entry Container, CheckButton Udp);
    private sealed record VariableLine(ListBoxRow Row, Entry Name, PasswordEntry Value);
    private sealed record VolumeLine(ListBoxRow Row, Entry Source, Entry Target, CheckButton ReadOnly);

    private readonly Scope scope;
    private readonly Action<string> created;
    private readonly Adw.Dialog dialog = Adw.Dialog.New();
    private readonly Adw.EntryRow image = Adw.EntryRow.New();
    private readonly Adw.EntryRow name = Adw.EntryRow.New();
    private readonly Adw.EntryRow command = Adw.EntryRow.New();
    private readonly Adw.SwitchRow localOnly = Adw.SwitchRow.New();
    private readonly Adw.SwitchRow start = Adw.SwitchRow.New();
    private readonly ListBox ports = BoxedList();
    private readonly ListBox variables = BoxedList();
    private readonly ListBox volumes = BoxedList();
    private readonly List<PortLine> portLines = [];
    private readonly List<VariableLine> variableLines = [];
    private readonly List<VolumeLine> volumeLines = [];
    private readonly LogPane output = new(120);
    private readonly Label error = Ui.ErrorLabel();
    private readonly Button createButton = Gtk.Button.NewWithLabel(UiText.Create);
    private readonly Button cancelButton = Gtk.Button.NewWithLabel(UiText.Cancel);
    private readonly Spinner busy = Spinner.New();
    private readonly Box form = Ui.VBox(18);
    private CancellationTokenSource? work;

    public CreatorDialog(Scope scope, string note, NewContainer initial, Action<string> created)
    {
        this.scope = scope;
        this.created = created;
        dialog.SetTitle(UiText.NewContainer);
        dialog.SetContentWidth(640);
        dialog.SetContentHeight(680);

        var header = Adw.HeaderBar.New();
        header.SetShowEndTitleButtons(false);
        header.SetShowStartTitleButtons(false);
        cancelButton.OnClicked += (_, _) =>
        {
            if (work is { } running) running.Cancel();
            else dialog.Close();
        };
        createButton.AddCssClass("suggested-action");
        createButton.OnClicked += (_, _) => Create();
        header.PackStart(cancelButton);
        header.PackEnd(createButton);
        header.PackEnd(busy);

        form.Append(Ui.Text(Localized.F(UiText.Destination, scope.Title), "dim-label"));
        if (note.Length > 0)
        {
            var icon = Image.NewFromIconName("dialog-information-symbolic");
            icon.SetValign(Align.Start);
            var text = Ui.Text(note);
            text.SetHexpand(true);
            var content = Ui.HBox(10);
            content.Append(icon);
            content.Append(text);
            var card = Ui.VBox(0);
            card.AddCssClass("card");
            card.Append(content.Margins(12, 12));
            form.Append(card);
        }

        var imageGroup = Adw.PreferencesGroup.New();
        imageGroup.SetTitle(UiText.ImageSection);
        image.SetTitle(UiText.ImageField);
        image.SetText(initial.Image);
        image.OnChanged += (_, _) => UpdateButtons();
        name.SetTitle(UiText.NameField);
        name.SetText(initial.Name);
        command.SetTitle(UiText.CommandField);
        command.SetText(initial.Command);
        imageGroup.Add(image);
        imageGroup.Add(name);
        imageGroup.Add(command);
        form.Append(imageGroup);

        localOnly.SetTitle(UiText.LocalOnlyTitle);
        localOnly.SetSubtitle(UiText.LocalOnlySubtitle);
        localOnly.SetActive(initial.LocalOnly);
        form.Append(Section(UiText.Ports, UiText.AddPort, AddPort, ports, localOnly));

        form.Append(Section(UiText.Variables, UiText.AddVariable, AddVariable, variables, null,
            UiText.VariablesNote));
        form.Append(Section(UiText.Volumes, UiText.AddVolume, AddVolume, volumes, null,
            UiText.VolumesNote));

        var startGroup = Adw.PreferencesGroup.New();
        start.SetTitle(UiText.StartAfterCreate);
        start.SetActive(initial.Start);
        startGroup.Add(start);
        form.Append(startGroup);

        output.Widget.SetVisible(false);
        var body = Ui.VBox(12);
        body.Append(form);
        body.Append(output.Widget);
        body.Append(error);
        body.Margins(12, 18);
        var clamp = Adw.Clamp.New();
        clamp.SetMaximumSize(640);
        clamp.SetChild(body);
        var scroll = ScrolledWindow.New();
        scroll.SetChild(clamp);
        scroll.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        scroll.SetVexpand(true);

        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(scroll);
        dialog.SetChild(view);
        foreach (var port in initial.Ports) AddPort(port, focus: false);
        foreach (var variable in initial.Variables) AddVariable(variable, focus: false);
        foreach (var volume in initial.Volumes) AddVolume(volume, focus: false);
        UpdateButtons();
    }

    public void Present(Widget parent)
    {
        dialog.Present(parent);
        image.GrabFocus();
    }

    public void Close() => dialog.ForceClose();

    private static ListBox BoxedList()
    {
        var list = ListBox.New();
        list.AddCssClass("boxed-list");
        list.SetSelectionMode(SelectionMode.None);
        list.SetVisible(false);
        return list;
    }

    private static Widget Section(string title, string add, System.Action onAdd, ListBox list, Widget? extra, string description = "")
    {
        var group = Adw.PreferencesGroup.New();
        group.SetTitle(title);
        if (description.Length > 0) group.SetDescription(description);
        var button = Gtk.Button.NewFromIconName("list-add-symbolic");
        button.SetTooltipText(add);
        button.AddCssClass("flat");
        button.OnClicked += (_, _) => onAdd();
        group.SetHeaderSuffix(button);
        var box = Ui.VBox(12);
        box.Append(group);
        box.Append(list);
        if (extra is not null)
        {
            var extraGroup = Adw.PreferencesGroup.New();
            extraGroup.Add(extra);
            box.Append(extraGroup);
        }
        return box;
    }

    private static Entry Field(string placeholder, string tooltip, int width)
    {
        var entry = Entry.New();
        entry.SetPlaceholderText(placeholder);
        entry.SetTooltipText(tooltip);
        entry.SetWidthChars(width);
        entry.SetHexpand(true);
        return entry;
    }

    private static ListBoxRow Line(params Widget[] widgets)
    {
        var line = Ui.HBox(8);
        foreach (var widget in widgets)
        {
            widget.SetValign(Align.Center);
            line.Append(widget);
        }
        var row = ListBoxRow.New();
        row.SetActivatable(false);
        row.SetChild(line.Margins(6, 10));
        return row;
    }

    private static Label Arrow() => Ui.Text("→", "dim-label");

    private void AddPort() => AddPort(new NewContainer.Port(), focus: true);

    private void AddPort(NewContainer.Port value, bool focus)
    {
        var host = Field("8080", UiText.HostPort, 6);
        var inner = Field("80", UiText.ContainerPort, 6);
        var udp = CheckButton.NewWithLabel("UDP");
        host.SetText(value.Host);
        inner.SetText(value.Container);
        udp.SetActive(value.Udp);
        PortLine? line = null;
        var remove = Ui.IconButton("user-trash-symbolic", UiText.Remove, () => Remove(ports, portLines, line!));
        line = new PortLine(Line(host, Arrow(), inner, udp, remove), host, inner, udp);
        portLines.Add(line);
        ports.Append(line.Row);
        ports.SetVisible(true);
        if (focus) host.GrabFocus();
    }

    private void AddVariable() => AddVariable(new NewContainer.Variable(), focus: true);

    private void AddVariable(NewContainer.Variable initial, bool focus)
    {
        var key = Field(UiText.VariablePlaceholder, UiText.VariableName, 12);
        key.SetText(initial.Name);
        var value = PasswordEntry.New();
        value.SetText(initial.Value);
        value.SetShowPeekIcon(true);
        value.SetHexpand(true);
        value.SetTooltipText(UiText.Value);
        VariableLine? line = null;
        var remove = Ui.IconButton("user-trash-symbolic", UiText.Remove, () => Remove(variables, variableLines, line!));
        line = new VariableLine(Line(key, value, remove), key, value);
        variableLines.Add(line);
        variables.Append(line.Row);
        variables.SetVisible(true);
        if (focus) key.GrabFocus();
    }

    private void AddVolume() => AddVolume(new NewContainer.Volume(), focus: true);

    private void AddVolume(NewContainer.Volume initial, bool focus)
    {
        var source = Field(UiText.VolumePlaceholderUnix, UiText.VolumeOrFolderTip, 14);
        var target = Field("/data", UiText.PathInContainer, 10);
        var readOnly = CheckButton.NewWithLabel(UiText.ReadOnly);
        source.SetText(initial.Source);
        target.SetText(initial.Target);
        readOnly.SetActive(initial.ReadOnly);
        var folder = Ui.IconButton("folder-open-symbolic", UiText.ChooseFolder, async () =>
        {
            var chooser = FileDialog.New();
            chooser.SetTitle(UiText.FolderToMount);
            try
            {
                var picked = await chooser.SelectFolderAsync(Ui.WindowOf(dialog));
                if (picked?.GetPath() is { } path) source.SetText(path);
            }
            catch (GLib.GException)
            {
                // Dismissed.
            }
        });
        VolumeLine? line = null;
        var remove = Ui.IconButton("user-trash-symbolic", UiText.Remove, () => Remove(volumes, volumeLines, line!));
        line = new VolumeLine(Line(source, folder, Arrow(), target, readOnly, remove), source, target, readOnly);
        volumeLines.Add(line);
        volumes.Append(line.Row);
        volumes.SetVisible(true);
        if (focus) source.GrabFocus();
    }

    private static void Remove<T>(ListBox list, List<T> lines, T line) where T : class
    {
        var row = line switch
        {
            PortLine p => p.Row,
            VariableLine v => v.Row,
            VolumeLine v => v.Row,
            _ => null,
        };
        if (row is not null) list.Remove(row);
        lines.Remove(line);
        list.SetVisible(lines.Count > 0);
    }

    private NewContainer Request() => new()
    {
        Image = image.GetText(),
        Name = name.GetText().Trim(),
        Command = command.GetText(),
        LocalOnly = localOnly.GetActive(),
        Start = start.GetActive(),
        Ports = portLines.Select(p => new NewContainer.Port { Host = p.Host.GetText().Trim(), Container = p.Container.GetText().Trim(), Udp = p.Udp.GetActive() }).ToList(),
        Variables = variableLines.Select(v => new NewContainer.Variable { Name = v.Name.GetText().Trim(), Value = v.Value.GetText() }).ToList(),
        Volumes = volumeLines.Select(v => new NewContainer.Volume { Source = v.Source.GetText().Trim(), Target = v.Target.GetText().Trim(), ReadOnly = v.ReadOnly.GetActive() }).ToList(),
    };

    private void UpdateButtons()
    {
        var running = work is not null;
        createButton.SetSensitive(!running && image.GetText().Trim().Length > 0);
        cancelButton.SetLabel(running ? UiText.Stopping : UiText.Cancel);
        form.SetSensitive(!running);
        busy.SetSpinning(running);
        busy.SetVisible(running);
        // Closing would leave the engine half way: stop explicitly with "Interrompi".
        dialog.SetCanClose(!running);
    }

    private async void Create()
    {
        error.Set("");
        var request = Request();
        try
        {
            request.Validate();
        }
        catch (Failure failure)
        {
            error.Set(failure.Message);
            return;
        }
        output.Clear();
        output.Widget.SetVisible(true);
        var buffer = new LogBuffer(32_768);
        var source = work = new CancellationTokenSource();
        var token = source.Token;
        UpdateButtons();
        var ticker = output.Follow(buffer);
        var stopped = UiText.CreateStopped;
        try
        {
            var id = await Backend.CreateAsync(request, scope, buffer.Append, token);
            work = null;
            ticker.Stop();
            UpdateButtons();
            created(id);
            dialog.Close();
            return;
        }
        catch (OperationCanceledException)
        {
            error.Set(stopped);
        }
        catch (Exception failure) when (failure is Failure or IOException or UnauthorizedAccessException)
        {
            error.Set(token.IsCancellationRequested ? stopped : failure.Message);
        }
        ticker.Stop();
        output.Show(buffer.Snapshot());
        work = null;
        UpdateButtons();
    }
}

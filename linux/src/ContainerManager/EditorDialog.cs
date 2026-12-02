using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>
/// Edits ports, variables and volumes. For Docker the change is applied by a verified
/// re-creation with backup; for Podman the editor produces only the plan.
/// </summary>
internal sealed class EditorDialog
{
    private readonly Resource item;
    private readonly Configuration config;
    private readonly System.Action refresh;
    private readonly Operations operations = Operations.Shared;
    private readonly Adw.Dialog dialog = Adw.Dialog.New();
    private readonly Adw.ViewStack pages = Adw.ViewStack.New();
    private readonly Adw.EntryRow hostPort = Adw.EntryRow.New();
    private readonly Adw.EntryRow containerPort = Adw.EntryRow.New();
    private readonly Adw.EntryRow variable = Adw.EntryRow.New();
    private readonly Adw.PasswordEntryRow value = Adw.PasswordEntryRow.New();
    private readonly Adw.EntryRow volume = Adw.EntryRow.New();
    private readonly Adw.EntryRow destination = Adw.EntryRow.New();
    private readonly Box preview = Ui.VBox(18);
    private readonly Label message = Ui.Text("");
    private readonly Label error = Ui.ErrorLabel();
    private readonly Button previewButton = Gtk.Button.NewWithLabel(UiText.Preview);
    private readonly Button applyButton = Gtk.Button.NewWithLabel(UiText.Apply);
    private readonly Button backButton = Gtk.Button.NewWithLabel(UiText.Back);
    private readonly Button saveButton = Gtk.Button.NewWithLabel(UiText.SavePlan);
    private readonly Spinner busy = Spinner.New();
    private Change change = new();
    private bool finished;

    public EditorDialog(Resource item, Configuration config, System.Action refresh)
    {
        this.item = item;
        this.config = config;
        this.refresh = refresh;
        dialog.SetTitle(UiText.EditContainer);
        dialog.SetContentWidth(580);
        dialog.SetContentHeight(620);

        var header = Adw.HeaderBar.New();
        previewButton.AddCssClass("suggested-action");
        previewButton.OnClicked += (_, _) => ShowPreview();
        applyButton.AddCssClass("destructive-action");
        applyButton.OnClicked += (_, _) => Apply();
        backButton.OnClicked += (_, _) => SetPage(preview: false);
        saveButton.OnClicked += (_, _) => SavePlan();
        header.PackEnd(previewButton);
        header.PackEnd(applyButton);
        header.PackStart(backButton);
        header.PackEnd(saveButton);
        header.PackEnd(busy);

        var form = Ui.VBox(18);
        form.Append(Ui.Text(item.Id.Scope.Title + " › " + item.Name, "dim-label"));
        form.Append(Group(UiText.TcpPublishing, (hostPort, UiText.HostPortField), (containerPort, UiText.ContainerPortField)));
        var variables = Group(UiText.AddOrUpdateVariable, (variable, UiText.NameShort));
        value.SetTitle(UiText.Value);
        variables.Add(value);
        form.Append(variables);
        form.Append(Group(UiText.AttachVolume, (volume, UiText.VolumeName), (destination, UiText.NewDestination)));
        pages.AddNamed(form, "form");
        pages.AddNamed(preview, "preview");

        var body = Ui.VBox(12);
        body.Append(pages);
        if (config.Limitation is { } limitation) body.Append(Ui.Text(limitation, "dim-label"));
        body.Append(message);
        body.Append(error);
        message.SetSelectable(true);
        message.SetVisible(false);
        body.Margins(12, 18);
        var clamp = Adw.Clamp.New();
        clamp.SetMaximumSize(580);
        clamp.SetChild(body);
        var scroll = ScrolledWindow.New();
        scroll.SetChild(clamp);
        scroll.SetPolicy(PolicyType.Never, PolicyType.Automatic);
        scroll.SetVexpand(true);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(scroll);
        dialog.SetChild(view);

        operations.Changed += Update;
        dialog.OnClosed += (_, _) => operations.Changed -= Update;
        SetPage(preview: false);
    }

    public void Present(Widget parent) => dialog.Present(parent);

    public void Close() => dialog.ForceClose();

    private static Adw.PreferencesGroup Group(string title, params (Adw.EntryRow Row, string Title)[] rows)
    {
        var group = Adw.PreferencesGroup.New();
        group.SetTitle(title);
        foreach (var (row, label) in rows)
        {
            row.SetTitle(label);
            group.Add(row);
        }
        return group;
    }

    private bool Active => operations.IsActive(item.Id);
    private bool Previewing => pages.GetVisibleChildName() == "preview";

    private void SetPage(bool preview)
    {
        pages.SetVisibleChildName(preview ? "preview" : "form");
        Update();
    }

    private void Update()
    {
        var active = Active;
        previewButton.SetVisible(!Previewing);
        applyButton.SetVisible(Previewing);
        backButton.SetVisible(Previewing);
        saveButton.SetVisible(Previewing);
        applyButton.SetSensitive(!active && config.Limitation is null && !finished);
        backButton.SetSensitive(!active && !finished);
        saveButton.SetSensitive(!active);
        busy.SetSpinning(active);
        busy.SetVisible(active);
        // The re-creation renames containers: it must not be left half way.
        dialog.SetCanClose(!active);
        error.Set(operations.Error(item.Id) ?? "");
    }

    private void ShowPreview()
    {
        change = new Change
        {
            HostPort = hostPort.GetText().Trim(),
            ContainerPort = containerPort.GetText().Trim(),
            Variable = variable.GetText().Trim(),
            Value = value.GetText(),
            Volume = volume.GetText().Trim(),
            Destination = destination.GetText().Trim(),
        };
        try
        {
            change.Validate();
        }
        catch (Failure failure)
        {
            message.Set(failure.Message);
            return;
        }
        message.Set("");
        while (preview.GetFirstChild() is { } child) preview.Remove(child);
        preview.Append(Ui.List(UiText.Differences, change.Differences(config)));
        var steps = Ui.VBox(6);
        if (item.Id.Scope.Engine == Engine.Docker)
        {
            steps.Append(Ui.Text(UiText.WhatHappens, "heading"));
            foreach (var line in new[]
            {
                Localized.F(UiText.EditStep1, item.Name),
                Localized.F(UiText.EditStep2, item.Name),
                UiText.EditStep3,
                Localized.F(UiText.EditStep4, config.Image),
                UiText.EditStep5,
            })
                steps.Append(Ui.Text(line));
        }
        else steps.Append(Ui.Text(UiText.PlanOnly));
        preview.Append(steps);
        SetPage(preview: true);
    }

    private async void SavePlan()
    {
        var chooser = FileDialog.New();
        chooser.SetInitialName(Localized.F(UiText.PlanFileName, item.Name));
        try
        {
            var file = await chooser.SaveAsync(Ui.WindowOf(dialog));
            if (file?.GetPath() is not { } path) return;
            var lines = new[] { item.Id.Scope.Title, item.Name, item.Id.Uid }.Concat(change.Differences(config)).Append(config.Limitation ?? "");
            await File.WriteAllTextAsync(path, string.Join("\n", lines) + "\n");
        }
        catch (GLib.GException)
        {
            // Dismissed.
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            message.Set(failure.Message);
        }
    }

    private void Apply()
    {
        var request = change;
        operations.Run(item, async () =>
        {
            var backup = await Backend.ApplyAsync(request, item, config);
            message.Set(Localized.F(UiText.OriginalKeptAs, backup));
            finished = true;
        }, () =>
        {
            Update();
            if (finished) refresh();
        });
    }
}

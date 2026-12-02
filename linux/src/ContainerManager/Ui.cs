using ContainerManager.Core;
using Gtk;

namespace ContainerManager.Linux;

/// <summary>Operations in progress per resource, shared by the inspector and the editor.</summary>
internal sealed class Operations
{
    public static Operations Shared { get; } = new();

    private readonly HashSet<ResourceId> active = [];
    private readonly Dictionary<ResourceId, string> errors = [];

    public event System.Action? Changed;

    public bool IsActive(ResourceId id) => active.Contains(id);

    public string? Error(ResourceId id) => errors.GetValueOrDefault(id);

    public async void Run(Resource item, Func<Task> operation, System.Action done)
    {
        if (!active.Add(item.Id)) return;
        errors.Remove(item.Id);
        Changed?.Invoke();
        try
        {
            await operation();
        }
        catch (Exception error) when (error is Failure or OperationCanceledException or IOException or HttpRequestException)
        {
            errors[item.Id] = error.Message;
        }
        finally
        {
            active.Remove(item.Id);
            Changed?.Invoke();
            done();
        }
    }
}

/// <summary>Stops a periodic GLib timeout on its next tick.</summary>
internal sealed class Ticker
{
    public bool Running { get; private set; } = true;

    public void Stop() => Running = false;

    public static Ticker Every(uint milliseconds, System.Action tick)
    {
        var ticker = new Ticker();
        GLib.Functions.TimeoutAdd(GLib.Constants.PRIORITY_DEFAULT, milliseconds, () =>
        {
            if (!ticker.Running) return false;
            tick();
            return true;
        });
        return ticker;
    }
}

/// <summary>Read-only monospace log with incremental updates and tail following.</summary>
internal sealed class LogPane
{
    private readonly TextView view = TextView.New();
    private string shown = "";

    public ScrolledWindow Widget { get; } = ScrolledWindow.New();

    public LogPane(int minHeight = 0)
    {
        view.SetEditable(false);
        view.SetCursorVisible(false);
        view.SetMonospace(true);
        view.SetTopMargin(6);
        view.SetBottomMargin(6);
        view.SetLeftMargin(8);
        view.SetRightMargin(8);
        view.AddCssClass("card");
        Widget.SetChild(view);
        Widget.SetVexpand(true);
        Widget.SetPolicy(PolicyType.Automatic, PolicyType.Automatic);
        if (minHeight > 0) Widget.SetMinContentHeight(minHeight);
    }

    /// <summary>
    /// Brings the view to <paramref name="text"/>, appending when possible: replacing 64 KB
    /// several times a second re-lays out everything. Follows the tail only when the user is
    /// already at the bottom.
    /// </summary>
    public void Show(string text)
    {
        if (text == shown) return;
        var adjustment = Widget.GetVadjustment();
        var atBottom = adjustment.GetValue() + adjustment.GetPageSize() >= adjustment.GetUpper() - 24;
        var buffer = view.GetBuffer();
        var (dropped, added) = LogDelta.Between(shown, text);
        if (dropped == 0 && added is not null)
        {
            buffer.GetEndIter(out var end);
            buffer.Insert(end, added, -1);
        }
        else buffer.SetText(text, -1);
        shown = text;
        if (atBottom)
        {
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_DEFAULT_IDLE, () =>
            {
                adjustment.SetValue(adjustment.GetUpper() - adjustment.GetPageSize());
                return false;
            });
        }
    }

    public void Clear() => Show("");

    /// <summary>Copies a buffer into the view at a fixed rate until stopped.</summary>
    public Ticker Follow(LogBuffer buffer, uint milliseconds = 300)
    {
        var seen = -1;
        return Ticker.Every(milliseconds, () =>
        {
            var (version, text) = buffer.Versioned();
            if (version == seen) return;
            seen = version;
            Show(text);
        });
    }
}

internal static class Ui
{
    public static Box VBox(int spacing) => Box.New(Orientation.Vertical, spacing);

    public static Box HBox(int spacing) => Box.New(Orientation.Horizontal, spacing);

    public static Label Text(string text, params string[] css)
    {
        var label = Label.New(text);
        label.SetXalign(0);
        label.SetWrap(true);
        foreach (var name in css) label.AddCssClass(name);
        return label;
    }

    /// <summary>A label for errors, hidden while empty.</summary>
    public static Label ErrorLabel()
    {
        var label = Text("", "error");
        label.SetSelectable(true);
        label.SetVisible(false);
        return label;
    }

    public static void Set(this Label label, string text)
    {
        label.SetText(text);
        label.SetVisible(text.Length > 0);
    }

    public static T Margins<T>(this T widget, int vertical, int horizontal) where T : Widget
    {
        widget.SetMarginTop(vertical);
        widget.SetMarginBottom(vertical);
        widget.SetMarginStart(horizontal);
        widget.SetMarginEnd(horizontal);
        return widget;
    }

    public static Button Button(string label, System.Action clicked, params string[] css)
    {
        var button = Gtk.Button.NewWithLabel(label);
        foreach (var name in css) button.AddCssClass(name);
        button.OnClicked += (_, _) => clicked();
        return button;
    }

    public static Button IconButton(string icon, string tooltip, System.Action clicked)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.SetTooltipText(tooltip);
        button.AddCssClass("flat");
        button.OnClicked += (_, _) => clicked();
        return button;
    }

    /// <summary>A row with a title and a selectable value, for read-only details.</summary>
    public static Adw.ActionRow Detail(string title, string value)
    {
        var row = Adw.ActionRow.New();
        // Engine values are plain text, never Pango markup.
        row.SetUseMarkup(false);
        row.SetTitle(title);
        row.SetSubtitle(value);
        row.SetSubtitleSelectable(true);
        row.AddCssClass("property");
        return row;
    }

    /// <summary>A group listing plain entries, or «Nessuno».</summary>
    public static Adw.PreferencesGroup List(string title, IEnumerable<string> entries)
    {
        var group = Adw.PreferencesGroup.New();
        group.SetTitle(title);
        var any = false;
        foreach (var entry in entries)
        {
            var row = Adw.ActionRow.New();
            row.SetUseMarkup(false);
            row.SetTitle(entry);
            row.SetTitleSelectable(true);
            group.Add(row);
            any = true;
        }
        if (!any)
        {
            var row = Adw.ActionRow.New();
            row.SetTitle(UiText.None);
            row.AddCssClass("dim-label");
            group.Add(row);
        }
        return group;
    }

    public static Task<bool> Confirm(Widget parent, string heading, string body, string action, bool destructive = false)
    {
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(heading, body);
        dialog.AddResponse("cancel", UiText.Cancel);
        dialog.AddResponse("ok", action);
        dialog.SetResponseAppearance("ok", destructive ? Adw.ResponseAppearance.Destructive : Adw.ResponseAppearance.Suggested);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, e) => done.TrySetResult(e.Response == "ok");
        dialog.Present(parent);
        return done.Task;
    }

    public static void Alert(Widget parent, string heading, string body)
    {
        var dialog = Adw.AlertDialog.New(heading, body);
        dialog.AddResponse("ok", UiText.Ok);
        dialog.Present(parent);
    }

    /// <summary>Window that owns <paramref name="widget"/>, for file dialogs.</summary>
    public static Window? WindowOf(Widget widget) => widget.GetRoot() as Window;
}

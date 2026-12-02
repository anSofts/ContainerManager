using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ContainerManager.Core;

namespace ContainerManager;

/// <summary>Operations in progress per resource, shared by the inspector and the editor.</summary>
public sealed class Operations
{
    public static Operations Shared { get; } = new();

    private readonly HashSet<ResourceId> active = [];
    private readonly Dictionary<ResourceId, string> errors = [];

    public event Action? Changed;

    public bool IsActive(ResourceId id) => active.Contains(id);

    public string? Error(ResourceId id) => errors.GetValueOrDefault(id);

    public async void Run(Resource item, Func<Task> operation, Action done)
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

/// <summary>Minimal change notification for the editable rows of the forms.</summary>
public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

public static class Ui
{
    public static void Show(this UIElement element, bool visible) => element.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Brings a read-only log box to <paramref name="text"/>, appending when possible.
    /// Replacing 64 KB several times a second forces a full re-layout; appending does not.
    /// The view follows the tail only when the user is already at the bottom.
    /// </summary>
    public static void ShowLog(TextBox box, string text)
    {
        var current = box.Text;
        if (current == text) return;
        var atBottom = box.VerticalOffset + box.ViewportHeight >= box.ExtentHeight - 24;
        var (dropped, added) = LogDelta.Between(current, text);
        if (dropped == 0 && added is not null) box.AppendText(added);
        else box.Text = text;
        if (atBottom) box.ScrollToEnd();
    }

    /// <summary>Copies a buffer into a log box at a fixed rate until stopped.</summary>
    public static DispatcherTimer Pump(LogBuffer buffer, TextBox box, int milliseconds = 300)
    {
        var seen = -1;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) =>
        {
            var (version, text) = buffer.Versioned();
            if (version == seen) return;
            seen = version;
            ShowLog(box, text);
        };
        timer.Start();
        return timer;
    }

    public static bool Confirm(Window? owner, string title, string message, string action) =>
        MessageBox.Show(owner!, message + "\n\n" + Localized.F(UiText.ConfirmQuestion, action), title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
}

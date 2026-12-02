using System.Windows;
using ContainerManager.Core;
using Microsoft.Win32;

namespace ContainerManager;

public sealed record ToolRow(string Engine, string Command, string Location, string Origin);

/// <summary>Where each engine CLI is found, with an optional user-chosen path.</summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
        Fill();
    }

    private void Fill()
    {
        ToolList.ItemsSource = Engines.All.Select(engine =>
        {
            var command = engine.Command();
            var custom = ToolSettings.Executable(command);
            string location;
            try
            {
                location = Cli.Executable(command);
            }
            catch (Failure failure)
            {
                location = custom is null ? UiText.Missing : failure.Message;
            }
            return new ToolRow(engine.Title(), command, location, custom is null ? UiText.DetectedAutomatically : UiText.ChosenPath);
        }).ToList();
    }

    private void OnChoose(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ToolRow row) return;
        var dialog = new OpenFileDialog { Title = Localized.F(UiText.ChooseProgram, row.Command + ".exe"), Filter = UiText.ProgramsFilter + "|*.exe", FileName = row.Command + ".exe" };
        if (dialog.ShowDialog(this) != true) return;
        ToolSettings.SetExecutable(row.Command, dialog.FileName);
        Fill();
    }

    private void OnAutomatic(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not ToolRow row) return;
        ToolSettings.SetExecutable(row.Command, null);
        Fill();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

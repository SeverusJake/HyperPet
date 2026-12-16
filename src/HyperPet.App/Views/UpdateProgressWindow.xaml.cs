using System.Windows;
using HyperPet.App.Update;

namespace HyperPet.App.Views;

/// <summary>
/// Shows download progress when an update starts from the tray or the launch
/// check, where no Settings window is open to show it.
/// </summary>
public partial class UpdateProgressWindow : Window
{
    private readonly string _version;

    public UpdateProgressWindow(string version)
    {
        _version = version;
        InitializeComponent();
        Report(0);
    }

    public void Report(int percent)
    {
        int value = UpdateProgressText.Clamp(percent);
        StatusText.Text = UpdateProgressText.Format(_version, value);
        DownloadProgressBar.IsIndeterminate = value >= 100;
        DownloadProgressBar.Value = value;
    }
}

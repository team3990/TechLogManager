using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using static TechLogManager.Utils;

namespace TechLogManager;

/// <summary>
/// Proposes an update in the corner of the window. It does not block the app and does not take the keyboard focus.
/// </summary>
public partial class UpdatePopup : Border
{
    private Func<Action<int>, Task>? _download;

    public UpdatePopup()
    {
        InitializeComponent();
    }

    /// <param name="download">Downloads the update, with a callback for the percentage.</param>
    public void Show(string version, Func<Action<int>, Task> download)
    {
        _download = download;
        TitleText.Text = $"Version {version} is available";
        MessageText.Text = "It will be installed when you close the app.";
        IsVisible = true;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e)
    {
        // Discarded: it is proposed again at the next start
        IsVisible = false;
    }

    private async void UpdateButton_Click(object? sender, RoutedEventArgs e)
    {
        ChoiceButtons.IsVisible = false;
        DownloadProgressBar.Value = 0;
        DownloadProgressBar.IsVisible = true;
        MessageText.Text = "Downloading... You can keep using the app.";

        try
        {
            await _download!(percent => Dispatcher.UIThread.Post(() => DownloadProgressBar.Value = percent));
            TitleText.Text = "Update ready";
            MessageText.Text = "It will be installed when you close the app.";
            CloseButton.IsVisible = true;
        }
        catch (Exception ex)
        {
            Log($"Could not download the update: {ex}");
            MessageText.Text = "The download failed. Check your internet connection and try again.";
            ChoiceButtons.IsVisible = true; // Update tries again
        }

        DownloadProgressBar.IsVisible = false;
    }
}

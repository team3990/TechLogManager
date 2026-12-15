using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace TechLogManager;

public static class Utils
{
    public static async Task ShowMessageDialog(this Window window, string title, string message)
    {
        await window.ShowDialog(title, message, "OK");
    }

    /// <summary>Returns true if <paramref name="confirmText"/> was clicked, false if cancelled or closed.</summary>
    public static async Task<bool> ShowConfirmDialog(this Window window, string title, string message,
        string confirmText)
    {
        return await window.ShowDialog(title, message, "Cancel", confirmText);
    }

    private static async Task<bool> ShowDialog(this Window window, string title, string message, string closeText,
        string? confirmText = null)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 400,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false
        };

        var stack = new StackPanel { Margin = new Thickness(20) };
        stack.Children.Add(new ScrollViewer
        {
            MaxHeight = 300,
            Margin = new Thickness(0, 0, 0, 20),
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 10
        };
        stack.Children.Add(buttons);

        var closeButton = new Button { Content = closeText, MinWidth = 100, IsCancel = true };
        closeButton.Click += (_, _) => dialog.Close(false);
        buttons.Children.Add(closeButton);

        if (confirmText != null)
        {
            var confirmButton = new Button { Content = confirmText, MinWidth = 100, Foreground = Brushes.Red };
            confirmButton.Click += (_, _) => dialog.Close(true);
            buttons.Children.Add(confirmButton);
        }

        dialog.Content = stack;
        return await dialog.ShowDialog<bool>(window);
    }

    public static void Log(string message)
    {
        Console.WriteLine(message);
    }

    extension(string str)
    {
        internal string WrapPath() => str.Replace("\\", "\\​").Replace("/", "/​");
    }
}

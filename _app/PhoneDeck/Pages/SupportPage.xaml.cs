using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace PhoneDeck.Pages;

public sealed partial class SupportPage : Page
{
    public SupportPage()
    {
        InitializeComponent();
    }

    private async void DonateButton_Click(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        try
        {
            if (sender is not Button button ||
                button.Tag is not string uriText ||
                !Uri.TryCreate(uriText, UriKind.Absolute, out var uri))
            {
                return;
            }

            await Launcher.LaunchUriAsync(uri);
        }
        catch (Exception ex)
        {
            MainWindow.Instance.ShowNotification(
                $"Не удалось открыть ссылку: {ex.Message}",
                InfoBarSeverity.Error,
                ex,
                "Support page");
        }
    }
}

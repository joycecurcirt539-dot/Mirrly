using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Mirrly.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace Mirrly.Pages;

public sealed partial class SupportPage : Page
{
    private const string CloudTipsUrl = "https://pay.cloudtips.ru/p/e8c24aee";
    private const string YandexTipsUrl = "https://tips.yandex.ru/guest/payment/3754149";
    private const string DaLinkUrl = "https://dalink.to/cartneyzix";

    private sealed record DonationMethodSpec(
        string Key,
        string Title,
        string Badge,
        string Description,
        string Url,
        string ButtonLabel,
        MirrlyQrStyleKind QrStyle,
        bool UseBundledCloudTipsAsset);

    private static readonly IReadOnlyDictionary<string, DonationMethodSpec> Methods =
        new Dictionary<string, DonationMethodSpec>(StringComparer.OrdinalIgnoreCase)
        {
            ["cloudtips"] = new DonationMethodSpec(
                "cloudtips",
                "CloudTips",
                "СБП · Mir Pay",
                "Отсканируйте QR-код камерой телефона или откройте страницу оплаты в браузере.",
                CloudTipsUrl,
                "Открыть CloudTips",
                MirrlyQrStyleKind.CloudTips,
                UseBundledCloudTipsAsset: true),
            ["yandex"] = new DonationMethodSpec(
                "yandex",
                "Яндекс Чаевые",
                "СБП · Яндекс Пэй",
                "Быстрый перевод через СБП или Яндекс Пэй по QR-коду и прямой ссылке.",
                YandexTipsUrl,
                "Открыть Яндекс Чаевые",
                MirrlyQrStyleKind.YandexTips,
                UseBundledCloudTipsAsset: false),
            ["dalink"] = new DonationMethodSpec(
                "dalink",
                "DaLink",
                "Карты · Кошельки",
                "Поддержка банковскими картами и электронными кошельками через DaLink.",
                DaLinkUrl,
                "Открыть DaLink",
                MirrlyQrStyleKind.DaLink,
                UseBundledCloudTipsAsset: false),
        };

    private static readonly string[] MethodKeys = ["cloudtips", "yandex", "dalink"];
    private readonly Dictionary<string, BitmapImage> _qrImageCache = new(StringComparer.OrdinalIgnoreCase);

    private string _activeMethodKey = "cloudtips";
    private int _qrSwitchGeneration;

    public SupportPage()
    {
        InitializeComponent();
        Loaded += SupportPage_Loaded;
    }

    private void SupportPage_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyMethodSelection(_activeMethodKey, animateQr: false);
    }

    private async void DonateMethodTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } ||
            string.Equals(key, _activeMethodKey, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _activeMethodKey = key;
        await ApplyMethodSelectionAsync(key, animateQr: true);
    }

    private void ApplyMethodSelection(string key, bool animateQr) =>
        _ = ApplyMethodSelectionAsync(key, animateQr);

    private async Task ApplyMethodSelectionAsync(string key, bool animateQr)
    {
        if (!Methods.TryGetValue(key, out var method))
        {
            method = Methods["cloudtips"];
            key = method.Key;
        }

        UpdateTabVisuals(key);

        DonateMethodTitleText.Text = method.Title;
        DonateMethodBadgeText.Text = method.Badge;
        DonateMethodDescriptionText.Text = method.Description;
        OpenDonateButton.Tag = method.Url;
        OpenDonateButtonText.Text = method.ButtonLabel;
        AutomationProperties.SetName(OpenDonateButton, $"Открыть {method.Title} для поддержки автора");

        var generation = ++_qrSwitchGeneration;
        try
        {
            var image = await GetOrCreateQrImageAsync(method);
            if (generation != _qrSwitchGeneration)
            {
                return;
            }

            DonateQrImage.Source = image;
            if (animateQr)
            {
                MirrlyMotion.AnimateReveal(DonateQrImage, fromY: 0f, fromScale: 0.94f, durationMs: 170);
            }
        }
        catch (Exception ex)
        {
            MainWindow.Instance.ShowNotification(
                $"Не удалось сформировать QR-код {method.Title}: {ex.Message}",
                InfoBarSeverity.Error,
                ex,
                "Support QR");
        }
    }

    private async Task<BitmapImage> GetOrCreateQrImageAsync(DonationMethodSpec method)
    {
        if (_qrImageCache.TryGetValue(method.Key, out var cached))
        {
            return cached;
        }

        if (method.UseBundledCloudTipsAsset)
        {
            var bundledUri = new Uri("ms-appx:///Assets/cloudtips-qr-code.png");
            var bundledImage = new BitmapImage(bundledUri);
            _qrImageCache[method.Key] = bundledImage;
            return bundledImage;
        }

        var pngBytes = await Task.Run(() => MirrlyQrCodeRenderer.RenderDonationQrPng(method.Url, method.QrStyle, pixelSize: 480));
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(pngBytes.AsBuffer());
        stream.Seek(0);

        var bitmap = new BitmapImage();
        await bitmap.SetSourceAsync(stream);
        _qrImageCache[method.Key] = bitmap;
        return bitmap;
    }

    private void UpdateTabVisuals(string activeKey)
    {
        var activeBg = new SolidColorBrush(Color.FromArgb(255, 27, 60, 102));
        var activeBorder = new SolidColorBrush(Color.FromArgb(255, 77, 163, 255));
        var activeFg = new SolidColorBrush(Color.FromArgb(255, 244, 248, 255));

        var idleBg = new SolidColorBrush(Color.FromArgb(255, 20, 26, 36));
        var idleBorder = new SolidColorBrush(Color.FromArgb(255, 35, 43, 57));
        var idleFg = new SolidColorBrush(Color.FromArgb(255, 164, 176, 196));

        foreach (var candidateKey in MethodKeys)
        {
            if (FindName($"DonateTab_{candidateKey}") is Button tabButton)
            {
                var isSelected = string.Equals(candidateKey, activeKey, StringComparison.OrdinalIgnoreCase);
                tabButton.Background = isSelected ? activeBg : idleBg;
                tabButton.BorderBrush = isSelected ? activeBorder : idleBorder;
                tabButton.BorderThickness = new Thickness(1);
                tabButton.Foreground = isSelected ? activeFg : idleFg;
            }
        }
    }

    private async void DonateButton_Click(object sender, RoutedEventArgs e)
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

    private void CopyDonateLinkButton_Click(object sender, RoutedEventArgs e)
    {
        var url = OpenDonateButton.Tag as string ?? CloudTipsUrl;
        var package = new DataPackage();
        package.SetText(url);
        Clipboard.SetContent(package);
        _ = MirrlyMotion.FlashIconConfirmAsync(CopyDonateLinkIcon);
    }
}

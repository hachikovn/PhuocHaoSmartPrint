using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Shared.Contracts;
using Shared.Core;

namespace Shared.UI;

public partial class SupportZaloCardControl : UserControl
{
    public SupportZaloCardControl()
    {
        InitializeComponent();
        Loaded += (_, _) => EnsureQrLoaded();
    }

    private void EnsureQrLoaded()
    {
        if (QrImage.Source is not null) return;
        try
        {
            var pngBytes = SupportContactHelper.GetZaloQrPngBytes(8);
            using var ms = new MemoryStream(pngBytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            QrImage.Source = bmp;
        }
        catch { }
    }

    private void OnOpenZaloClicked(object sender, RoutedEventArgs e) =>
        SupportContactHelper.OpenZaloSupportInBrowser();

    private void OnOpenGitHubClicked(object sender, RoutedEventArgs e) =>
        SupportContactHelper.OpenUrlSafely(BrandConstants.GitHubReleasesPageUrl);
}

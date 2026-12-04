using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Shared.UI;

public partial class PhuocHaoLogoControl : UserControl
{
    public static readonly DependencyProperty ShowWhitePillProperty =
        DependencyProperty.Register(
            nameof(ShowWhitePill),
            typeof(bool),
            typeof(PhuocHaoLogoControl),
            new PropertyMetadata(true, OnShowWhitePillChanged));

    public bool ShowWhitePill
    {
        get => (bool)GetValue(ShowWhitePillProperty);
        set => SetValue(ShowWhitePillProperty, value);
    }

    public PhuocHaoLogoControl()
    {
        InitializeComponent();
        UpdatePillAppearance();
    }

    private static void OnShowWhitePillChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PhuocHaoLogoControl ctrl)
            ctrl.UpdatePillAppearance();
    }

    private void UpdatePillAppearance()
    {
        if (PillContainer is null) return;
        PillContainer.Background = ShowWhitePill ? Brushes.White : Brushes.Transparent;
        PillContainer.Padding = ShowWhitePill ? new Thickness(8, 4, 8, 4) : new Thickness(0);
    }
}

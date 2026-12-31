using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Controls.Components;

public sealed partial class ContainerSettingsControl : ContainerSettingsControlBase
{
    public ContainerSettingsControl() => InitializeComponent();
    protected override void OnSettingsChanged() => Bindings.Update();

    private Visibility ShowOrientation(LayoutKind kind) =>
        kind is LayoutKind.StackPanel or LayoutKind.WrapPanel ? Visibility.Visible : Visibility.Collapsed;

    private Visibility ShowGrid(LayoutKind kind) =>
        kind == LayoutKind.Grid ? Visibility.Visible : Visibility.Collapsed;
}

using System.Numerics;
using Microsoft.UI.Xaml.Controls;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.ViewModels;
using Windows.Foundation;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Hosting;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Views;

public sealed partial class SceneManagerPage
{
    private readonly UISettings _monitorPanelUiSettings = new();

    private void OnRightToolbarPanelLoaded(object sender, RoutedEventArgs args) => UpdateRightToolbarMinWidth();

    private void UpdateRightToolbarMinWidth()
    {
        if (!_loaded)
        {
            return;
        }

        RightToolbarPanel.Measure(new Size(double.PositiveInfinity, 48));
        var desired = Math.Ceiling(RightToolbarPanel.DesiredSize.Width);
        RightToolbarColumn.MinWidth = Math.Max(360d, desired);
    }

    private void OnDisplayTopologyChanged(object? sender, EventArgs args) =>
        _ = OnViewAsync(() =>
        {
            ViewModel.RefreshMonitors();
            UpdateRightToolbarMinWidth();
            if (!ViewModel.IsMultiMonitorMode && ViewModel.IsMonitorPanelOpen)
            {
                CloseMonitorPanel();
            }
            else if (ViewModel.IsMonitorPanelOpen)
            {
                MonitorSelector.UpdateTopologyLayout();
            }
        });

    private void OnMonitorBindingsChanged(object? sender, EventArgs args) =>
        _ = OnViewAsync(() =>
        {
            ViewModel.RefreshMonitors();
            UpdateRightToolbarMinWidth();
            if (ViewModel.IsMonitorPanelOpen)
            {
                MonitorSelector.UpdateTopologyLayout();
            }
        });

    private void OnMonitorProfilesChanged(object? sender, EventArgs args) =>
        _ = OnViewAsync(ViewModel.RefreshProfiles);

    private void OnMonitorSelectorButtonClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel.IsMonitorPanelOpen)
        {
            CloseMonitorPanel();
        }
        else
        {
            OpenMonitorPanel();
        }
    }

    private void OpenMonitorPanel()
    {
        if (!_loaded || !ViewModel.IsMultiMonitorMode)
        {
            return;
        }

        _displayTopology?.Refresh();
        ViewModel.RefreshMonitors();
        if (!ViewModel.IsMultiMonitorMode)
        {
            return;
        }

        ViewModel.IsMonitorPanelOpen = true;
        MonitorOverlayHost.Visibility = Visibility.Visible;
        MonitorSelector.Width = Math.Max(320, Math.Min(MonitorSelector.MaxWidth, Math.Max(320, ActualWidth - 32)));
        MonitorOverlayHost.UpdateLayout();
        MonitorSelector.UpdateTopologyLayout();
        AnimateMonitorPanelEntrance();
        UpdateBackButtonVisibility();
    }

    private void CloseMonitorPanel()
    {
        if (!ViewModel.IsMonitorPanelOpen && MonitorOverlayHost.Visibility == Visibility.Collapsed)
        {
            return;
        }

        var panelVisual = ElementCompositionPreview.GetElementVisual(MonitorSelector);
        var scrimVisual = ElementCompositionPreview.GetElementVisual(MonitorOverlayScrim);
        panelVisual.StopAnimation("Translation");
        panelVisual.StopAnimation("Opacity");
        scrimVisual.StopAnimation("Opacity");
        panelVisual.Properties.InsertVector3("Translation", Vector3.Zero);
        panelVisual.Opacity = 1f;
        scrimVisual.Opacity = 1f;

        ViewModel.IsMonitorPanelOpen = false;
        MonitorOverlayHost.Visibility = Visibility.Collapsed;
        UpdateRightToolbarMinWidth();
        UpdateBackButtonVisibility();
    }

    private void AnimateMonitorPanelEntrance()
    {
        // Animate Composition Translation instead of Visual.Offset so XAML HorizontalAlignment="Center" layout offset is preserved.
        ElementCompositionPreview.SetIsTranslationEnabled(MonitorSelector, true);
        var panelVisual = ElementCompositionPreview.GetElementVisual(MonitorSelector);
        var scrimVisual = ElementCompositionPreview.GetElementVisual(MonitorOverlayScrim);

        if (!_monitorPanelUiSettings.AnimationsEnabled)
        {
            panelVisual.StopAnimation("Translation");
            panelVisual.StopAnimation("Opacity");
            scrimVisual.StopAnimation("Opacity");
            panelVisual.Properties.InsertVector3("Translation", Vector3.Zero);
            panelVisual.Opacity = 1f;
            scrimVisual.Opacity = 1f;
            return;
        }

        var compositor = panelVisual.Compositor;
        var decelerate = compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0f, 1f));

        var translationAnimation = compositor.CreateVector3KeyFrameAnimation();
        translationAnimation.Duration = TimeSpan.FromMilliseconds(220);
        translationAnimation.InsertKeyFrame(0f, new Vector3(0f, -24f, 0f));
        translationAnimation.InsertKeyFrame(1f, Vector3.Zero, decelerate);

        var opacityAnimation = compositor.CreateScalarKeyFrameAnimation();
        opacityAnimation.Duration = TimeSpan.FromMilliseconds(167);
        opacityAnimation.InsertKeyFrame(0f, 0f);
        opacityAnimation.InsertKeyFrame(1f, 1f, compositor.CreateLinearEasingFunction());

        var scrimAnimation = compositor.CreateScalarKeyFrameAnimation();
        scrimAnimation.Duration = TimeSpan.FromMilliseconds(167);
        scrimAnimation.InsertKeyFrame(0f, 0f);
        scrimAnimation.InsertKeyFrame(1f, 1f, compositor.CreateLinearEasingFunction());

        panelVisual.StartAnimation("Translation", translationAnimation);
        panelVisual.StartAnimation("Opacity", opacityAnimation);
        scrimVisual.StartAnimation("Opacity", scrimAnimation);
    }

    private void OnMonitorOverlayScrimPressed(object sender, PointerRoutedEventArgs args)
    {
        args.Handled = true;
        CloseMonitorPanel();
    }

    private void OnMonitorPanelCloseRequested(object? sender, EventArgs args) => CloseMonitorPanel();

    private void OnMonitorPanelChangeSceneRequested(object? sender, EventArgs args)
    {
        CloseMonitorPanel();
        if (ViewModel.SelectedMonitor is { } selected)
        {
            this.ShowToast($"请点击下方场景卡片，为显示器 {selected.DisplayIndex} 设置场景");
        }
    }

    private void OnMonitorPanelRemoveSceneRequested(object? sender, EventArgs args) =>
        TryAction(() =>
        {
            var removedIndex = ViewModel.SelectedMonitor?.DisplayIndex;
            ViewModel.RemoveSelectedMonitorScene();
            if (removedIndex is { } index)
            {
                this.ShowSuccessToast($"已移除显示器 {index} 的场景");
            }
        });

    private async void OnMonitorPanelSaveProfileRequested(object? sender, EventArgs args)
    {
        try
        {
            await _dialogGate.WaitAsync();
            try
            {
                if (!_loaded)
                {
                    return;
                }

                ViewModel.DialogName = "";
                ViewModel.DialogNameError = "";
                PrepareDialog(SaveMonitorProfileDialog);
                if (await SaveMonitorProfileDialog.ShowAsync() == ContentDialogResult.Primary && _loaded)
                {
                    var saved = ViewModel.SaveMonitorProfile(ViewModel.DialogName.Trim());
                    this.ShowSuccessToast($"已保存配置方案：{saved.Name}");
                }
            }
            finally
            {
                _dialogGate.Release();
            }
        }
        catch (Exception exception)
        {
            ShowError(exception);
        }
    }

    private void OnSaveMonitorProfilePrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(ViewModel.DialogName))
        {
            return;
        }

        args.Cancel = true;
        ViewModel.DialogNameError = "配置方案名称不能为空";
    }

    private void OnMonitorPanelLoadProfileRequested(object? sender, MonitorProfileListItem profile) =>
        TryAction(() =>
        {
            var result = ViewModel.LoadMonitorProfile(profile.Id);
            if (result.MissingSceneCount > 0)
            {
                ShowMessage(
                    $"已加载配置方案：{result.ProfileName}",
                    $"其中 {result.MissingSceneCount} 个已绑定的场景不存在，已跳过或保持当前设置。",
                    InfoBarSeverity.Warning);
            }
            else
            {
                this.ShowSuccessToast($"已加载配置方案：{result.ProfileName}");
            }
        });

    private void OnMonitorPanelDeleteProfileRequested(object? sender, MonitorProfileListItem profile) =>
        TryAction(() =>
        {
            ViewModel.DeleteMonitorProfile(profile.Id);
            this.ShowSuccessToast($"已删除配置方案：{profile.Name}");
        });
}

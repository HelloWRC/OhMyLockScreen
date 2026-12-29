using FluentIcons.Common;
using OhMyLockScreen.Shared.Abstractions.Controls;
using OhMyLockScreen.Shared.Attributes;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.ViewModels;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Input;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace OhMyLockScreen.Views.Editor;

[EditorPanelInfo("omls.library", "组件库", Icon.Apps, EditorDockGroup.LeftBottom, true)]
public sealed partial class ComponentLibraryPanel : EditorPanelPageBase
{
    private const string SceneDragDataFormat = "OhMyLockScreen.SceneEditor.Drag";
    private SceneEditorPage _host = null!;
    private SceneEditorViewModel ViewModel => _host.ViewModel;
    internal ComponentRegisterInfo? DraggedItem { get; private set; }

    public ComponentLibraryPanel()
    {
        InitializeComponent();
        ComponentLibrary.AddHandler(PointerPressedEvent, new PointerEventHandler(OnLibraryPointerPressed), true);
        ComponentLibrary.PointerEntered += OnLibraryPointerEntered;
        Unloaded += (_, _) => _host.CancelComponentDrag(this);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            ComponentLibrary.ItemContainerStyle = (Style)Resources["Windows10EditorListItemStyle"];
        }
    }

    internal void Attach(SceneEditorPage host) => _host = host;

    private void OnLibraryPointerEntered(object sender, PointerRoutedEventArgs args) =>
        ComponentLibrary.CanDragItems = args.Pointer.PointerDeviceType != PointerDeviceType.Mouse;

    private void OnLibraryPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        // 鼠标和场景树共用应用内拖放，触摸和笔仍交由 ListView 处理。
        ComponentLibrary.CanDragItems = args.Pointer.PointerDeviceType != PointerDeviceType.Mouse;
        if (ComponentLibrary.CanDragItems || !Context.IsActive
            || SceneEditorPage.FindData<ComponentRegisterInfo>(args.OriginalSource as DependencyObject) is not { } info)
        {
            return;
        }

        _host.ArmComponentDrag(this, args, () => DraggedItem = info);
    }

    private void OnAddComponentDoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        var info = SceneEditorPage.FindData<ComponentRegisterInfo>(args.OriginalSource as DependencyObject);
        if (!Context.IsActive || info == null || !ViewModel.AddComponentCommand.CanExecute(info))
        {
            return;
        }

        _host.TryAction(() => ViewModel.AddComponentCommand.Execute(info));
        args.Handled = true;
    }

    private void OnLibraryDragItemsStarting(object sender, DragItemsStartingEventArgs args)
    {
        var info = args.Items.OfType<ComponentRegisterInfo>().FirstOrDefault();
        if (!ComponentLibrary.CanDragItems || !Context.IsActive || info == null)
        {
            args.Cancel = true;
            return;
        }

        _host.ClearDragPayload();
        DraggedItem = info;
        args.Data.SetText(SceneDragDataFormat);
        args.Data.RequestedOperation = DataPackageOperation.Copy;
    }

    private void OnDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (DraggedItem != null)
        {
            _host.ClearDragPayload();
        }
    }

    internal void ClearDrag() => DraggedItem = null;

    internal void Detach()
    {
        Bindings.StopTracking();
        _host.CancelComponentDrag(this);
        ClearDrag();
        ComponentLibrary.ItemsSource = null;
    }
}

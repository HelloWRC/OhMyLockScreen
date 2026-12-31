using System.Numerics;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Services.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Helpers.UI;
using OhMyLockScreen.Shared.Models.FeatureHost;
using OhMyLockScreen.Shared.Models.Scene;
using OhMyLockScreen.Shared.Services.Scene;
using OhMyLockScreen.ViewModels;
using Windows.Foundation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class ManagedEditorTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("Reused inspector commands and subscriptions move to the selected component", () =>
        {
            var oldFeature = new FeatureInfo { Settings = new OpacityFeatureSettings() };
            var nextFeature = new FeatureInfo { Settings = new OpacityFeatureSettings() };
            var first = new ComponentSettings { Features = [oldFeature] };
            var second = new ComponentSettings { Features = [nextFeature] };
            using var section = new InspectorSection("Opacity", null, first, oldFeature.Settings, first, oldFeature);
            section.IsExpanded = false;
            section.Rebind(second, nextFeature.Settings, nextFeature);
            var notifications = 0;
            section.PropertyChanged += (_, _) => notifications++;
            oldFeature.IsEnabled = false;
            Check(notifications == 0 && section.IsFeatureEnabled && !section.IsExpanded,
                "A previous owner changed the reused section or lost the collapsed state.");
            nextFeature.IsEnabled = false;
            Check(notifications > 0 && !section.IsFeatureEnabled, "The new settings were not observed.");
            section.ToggleEnabledCommand.Execute(null);
            Check(!oldFeature.IsEnabled && nextFeature.IsEnabled && section.IsExpanded,
                "The toggle did not apply to the new feature.");
            section.RemoveCommand.Execute(null);
            Check(first.Features.Contains(oldFeature) && second.Features.Count == 0, "Removed a feature on the wrong node.");
        });

        run("Opacity editor receives only base changes while the renderer sees overrides", () =>
        {
            var model = new OpacityFeatureSettings { Opacity = 0.8 };
            using var editor = new OpacitySettingsViewModel(model);
            editor.Attach();
            var notifications = new List<string?>();
            editor.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
            model.SetTemporaryValue(OpacityFeatureSettings.OpacityProperty, 0.3);
            Check(editor.OpacityPercent == 80 && notifications.Count == 0, "Override reached opacity editor.");
            editor.OpacityPercent = 60;
            Check(model.Opacity == 0.3 && editor.Opacity == 0.6 && notifications.SequenceEqual(["Opacity", "OpacityPercent"]),
                "Masked edit was lost or notified more than once.");
            model.ClearTemporaryValue(OpacityFeatureSettings.OpacityProperty);
            Check(model.Opacity == 0.6 && notifications.Count == 2, "Clearing override changed the editor.");
        });

        run("Inspector, tree toggles and layout selectors edit base state independently of canvas state", () =>
        {
            var layer = new LayerSettings { Kind = LayoutKind.Grid };
            var container = new ContainerComponentSettings();
            var component = new ComponentSettings { Settings = container };
            var registry = new ComponentRegistryService([]);
            var parent = new SceneTreeItem(layer, null, registry);
            var child = new SceneTreeItem(component, parent, registry);
            layer.SetTemporaryValue(LayerSettings.NameProperty, "临时名称");
            layer.SetTemporaryValue(LayerSettings.IsVisibleProperty, false);
            component.SetTemporaryValue(ComponentSettings.IsLockedProperty, true);
            Check(parent.Title == "图层" && parent.IsVisible && !child.IsLocked &&
                child.IsEffectivelyHidden && child.IsEffectivelyLocked, "Canvas state leaked into tree controls.");
            parent.IsHidden = true;
            child.IsLocked = true;
            layer.ClearTemporaryValue(LayerSettings.IsVisibleProperty);
            component.ClearTemporaryValue(ComponentSettings.IsLockedProperty);
            Check(!layer.IsVisible && component.IsLocked, "A toggle matching the override was discarded.");

            var feature = new FeatureInfo();
            using var section = new InspectorSection("Test", null, component, null, component, feature);
            feature.SetTemporaryValue(FeatureInfo.IsEnabledProperty, false);
            Check(section.IsFeatureEnabled && section.IsExpanded && !section.IsFeatureActive, "Override changed inspector expansion.");
            section.ToggleEnabledCommand.Execute(null);
            Check(!section.IsFeatureEnabled && !section.IsExpanded, "Toggle used the runtime state.");

            using var layout = new LayoutPanelSettingsViewModel { Model = layer };
            layout.Attach();
            layer.SetTemporaryValue(LayerSettings.KindProperty, LayoutKind.Canvas);
            layer.SetTemporaryValue(LayerSettings.SpacingProperty, 40);
            Check(layout.ShowGridDefinitions && layout.Spacing == 8, "Layer controls reflected temporary layout.");
            layout.Model = container;
            container.SetTemporaryValue(ContainerComponentSettings.SpacingProperty, 50);
            Check(layout.Spacing == 10, "Container default was shared with the layer.");
            var changes = 0;
            layout.PropertyChanged += (_, e) => changes += e.PropertyName == nameof(layout.Spacing) ? 1 : 0;
            layer.Spacing = 15;
            layout.Spacing = 25;
            Check(layout.Spacing == 25 && container.Spacing == 50 && changes == 1, "Layout model replacement lost the base subscription.");
        });

        run("Auto sizing ignores temporary content and layout edits preserve unedited base values", () =>
        {
            var text = new TextComponentSettings();
            var component = new ComponentSettings { Settings = text };
            var target = new ComponentPresenter { Settings = component, ActualWidth = 100, ActualHeight = 50 };
            var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Check(layout.Width == 100 && layout.Height == 50, "Automatic dimensions did not synchronize.");
            text.SetTemporaryValue(TextComponentSettings.TextProperty, "Temporary content");
            target.Resize(400, 150);
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Check(layout.Width == 100 && layout.Height == 50, "Temporary content wrote measured sizes back.");
            layout.Margin = new Thickness(1, 2, 3, 4);
            layout.SetTemporaryValue(LayoutFeatureSettings.MarginProperty, new Thickness(99));
            layout.SetTemporaryValue(LayoutFeatureSettings.WidthProperty, 300);
            using var margins = new LayoutMarginsViewModel(layout);
            margins.Left = 5;
            Check(layout.BaseValues.Margin == new Thickness(5, 2, 3, 4), "Margin edit copied other temporary sides.");
            var bounds = SceneLayoutEditing.GetLayoutBounds(target, new Canvas(), new Rect(0, 0, 500, 400), layout);
            Check(bounds.X == 5 && bounds.Width == 100 && bounds.Height == 50, "Drag started from temporary bounds.");
            SceneLayoutEditing.ApplyBounds(layout, 20, 30, 100, 50, 500, 400, resize: false);
            Check(layout.Width == 300 && layout.BaseValues.Width == 100, "Moving a node copied a temporary width.");
        });

        run("A temporary change in an Auto column cannot persist the measured width of its Star sibling", () =>
        {
            var text = new TextComponentSettings { Text = "Short" };
            var sibling = new ComponentSettings { Settings = text };
            var component = new ComponentSettings
            {
                Features = [new FeatureInfo { Id = "omls.features.layout.grid", Settings = new GridLayoutFeatureSettings { Column = 1 } }]
            };
            var layout = SceneLayoutEditing.GetLayout(component, create: true)!;
            layout.HorizontalAlignment = HorizontalAlignment.Stretch;
            var layer = new LayerSettings
            {
                Kind = LayoutKind.Grid,
                Columns = [new GridElement { Mode = GridElementMode.Auto }, new GridElement()],
                Children = [sibling, component]
            };
            var target = new ComponentPresenter
            {
                Settings = component,
                VisualParent = new Grid { VisualParent = new LayerPresenter { Layer = layer } },
                ActualWidth = 400,
                ActualHeight = 50
            };
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            var saves = 0;
            using var graph = new ObservableSettingsGraph(layer, (_, _, _) => saves++);

            text.SetTemporaryValue(TextComponentSettings.TextProperty, "Temporarily wider content");
            target.Resize(200, 50);
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Check(layout.BaseValues.Width == 400 && saves == 0, "A sibling override changed the saved width.");

            text.ClearTemporaryValue(TextComponentSettings.TextProperty);
            target.Resize(400, 50);
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Check(saves == 0, "Clearing a sibling override requested a save.");
            target.Resize(350, 50);
            SceneLayoutEditing.SynchronizeAutoSize(layout, target);
            Check(layout.BaseValues.Width == 350 && saves == 1, "Normal size synchronization did not resume.");
        });

        run("Inspecting a temporarily enabled layout does not create persistent settings", () =>
        {
            var feature = new FeatureInfo { Id = "omls.features.layout.layout", IsEnabled = false };
            var component = new ComponentSettings { Features = [feature] };
            var saves = 0;
            using var graph = new ObservableSettingsGraph(component, (_, _, _) => saves++);
            feature.SetTemporaryValue(FeatureInfo.IsEnabledProperty, true);
            _ = SceneLayoutEditing.GetLayout(component, create: false);
            feature.ClearTemporaryValue(FeatureInfo.IsEnabledProperty);
            Check(feature.Settings == null && saves == 0, "Reading a temporary layout created settings.");
        });

        run("Linked transform edits and pointer deltas start from base values", () =>
        {
            var model = new TransformFeatureSettings();
            using var panel = new TransformSettingsViewModel(model);
            panel.Attach();
            model.SetTemporaryValue(TransformSettingsBase.ScaleXProperty, 2d);
            model.SetTemporaryValue(TransformSettingsBase.IsScaleLockedProperty, false);
            panel.ScaleX = 3;
            Check(model.ScaleX == 2 && panel.ScaleX == 3 && model.ScaleY == 3, "Linked scale used temporary ratio or lock.");
            panel.Reset();
            var displayed = SceneTransformEditing.BuildSelfMatrix(model, 100, 100);
            var corner = displayed.Map(new Point(100, 100));
            Check(SceneTransformEditing.TryBeginScaleDrag(model, 100, 100, ResizeCorner.BottomRight,
                displayed, BrushEditorMatrix.Identity, corner, out var scale), "Failed to start scale drag.");
            SceneTransformEditing.UpdateScaleDrag(scale, model, corner, false);
            Check(panel.ScaleX == 1 && panel.ScaleY == 1, "A stationary pointer committed temporary scale.");
            SceneTransformEditing.UpdateScaleDrag(scale, model, new Point(corner.X + 50, corner.Y + 50), false);
            Check(panel.ScaleX == 2 && panel.ScaleY == 2, "Pointer delta did not use base scale.");

            var projection = new Transform3DFeatureSettings { TranslateX = 10, TranslateY = 20 };
            projection.SetTemporaryValue(TransformSettingsBase.TranslateYProperty, 200d);
            var handles = TransformHandleLayout.Create(TransformHandleMode.Translate, projection, 100, 100, Matrix4x4.Identity);
            new TransformAxisDrag(projection, handles, TransformAxis.X, new Point()).Update(new Point(15, 0), false);
            Check(projection.TranslateX == 25 && projection.TranslateY == 200 && projection.BaseValues.TranslateY == 20,
                "Axis drag copied an unrelated temporary translation.");
        });

        run("3D translation follows the displayed axis and adds its delta to the base translation", () =>
        {
            var model = new Transform3DFeatureSettings { TranslateY = 20 };
            model.SetTemporaryValue(TransformSettingsBase.RotationProperty, 90d);
            model.SetTemporaryValue(TransformSettingsBase.TranslateYProperty, 200d);
            var handles = TransformHandleLayout.Create(TransformHandleMode.Translate, model, 100, 100, Matrix4x4.Identity);
            var drag = new TransformAxisDrag(model, handles, TransformAxis.X, handles.Origin);
            drag.Update(new Point(handles.Origin.X, handles.Origin.Y + 15), false);
            Check(model.TranslateX == 0 && model.TranslateY == 200 && model.BaseValues.TranslateY == 35,
                "Dragging the visible X axis down did not add 15 to the base Y translation.");
            Check(model.Rotation == 90 && model.BaseValues.Rotation == 0, "Translation committed the temporary rotation.");
        });

        run("Projected rotation measures the angle around the displayed origin and edits the base angle", () =>
        {
            var model = new Transform3DFeatureSettings { Rotation = 20 };
            model.SetTemporaryValue(TransformSettingsBase.RotationProperty, 0d);
            model.SetTemporaryValue(TransformSettingsBase.OriginXProperty, 0d);
            var drag = ProjectedTransformDrag.Begin(model, model, 100, 100, ScenePlane.Identity,
                ResizeCorner.BottomRight, new Point(50, -28))!;
            // 绕可见原点 (0, 50) 顺时针转过 90°，基础原点仍在 (50, 50)。
            drag.Rotate(model, new Point(78, 100), false);
            Check(model.Rotation == 0 && model.BaseValues.Rotation == 110, "Rotation used the hidden base origin or angle override.");
            Check(model.OriginX == 0 && model.BaseValues.OriginX == 0.5, "Rotation changed the base origin.");
        });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

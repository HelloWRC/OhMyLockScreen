using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Scene;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Media.Media3D;
using OhMyLockScreen.Shared.Controls.UI;
using OhMyLockScreen.Shared.Controls.Editing;
using Windows.Storage;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace ComponentBackgroundPreview;

public sealed partial class App
{
    private async void LaunchTransformPreview()
    {
        var report = Path.Combine(ApplicationData.Current.LocalFolder.Path, "transform3d-report.txt");
        File.WriteAllText(report, "RUNNING");
        try
        {
            var root = (Grid)((DataTemplate)Resources["TransformPreview"]).LoadContent();
            var clock = (Border)root.FindName("Clock");
            var layer = (Grid)root.FindName("Layer");
            var editor = (TransformSettingsControl)root.FindName("TransformEditor");
            var handles = (TransformHandles3D)root.FindName("Handles");
            var scroll = (ScrollViewer)root.FindName("Inspector");
            var projection = new Transform3DFeatureSettings { TranslateZ = 500 };
            var cameraHost = (ChainedDecorator)root.FindName("CameraHost");
            cameraHost.Chain = new();
            var cameraSettings = new CameraFeatureSettings();
            using var camera = new CameraFeature();
            camera.SetSettings(cameraSettings);
            camera.Attach(cameraHost);
            ((OhMyLockScreen.Shared.Controls.Editing.PropertyEditor)root.FindName("CameraEditor")).Source = cameraSettings;
            var flat = new TransformFeatureSettings();
            using var three = new Transform3DFeature();
            using var two = new TransformFeature();
            three.SetSettings(projection);
            two.SetSettings(flat);
            editor.SetSettings(projection);
            three.Attach(clock);
            two.Attach(clock);
            Window.Current.Content = root;
            Window.Current.Activate();
            await Task.Delay(400);

            double RightEdge(string name)
            {
                var element = (FrameworkElement)editor.FindName(name);
                return element.TransformToVisual(editor).TransformPoint(new Point(element.ActualWidth, 0)).X;
            }

            var right = RightEdge("TranslateYInput");
            foreach (var name in new[] { "ResetTransformButton", "ScaleLockButton", "TranslateXInput",
                "TranslateZInput", "ScaleXInput", "ScaleYInput", "ScaleZInput" })
            {
                if (Math.Abs(RightEdge(name) - right) > 1)
                    throw new InvalidOperationException($"{name} is not aligned with the right edge of the sliders.");
            }

            foreach (var name in new[] { "TranslateXInput", "TranslateZInput", "RotationYInput", "ScaleXInput",
                "ScaleZInput", "OriginYInput", "OriginZInput" })
            {
                VerifySliderTravel((DraggableNumberBox)editor.FindName(name), -40);
            }

            foreach (var name in new[] { "ScaleXInput", "ScaleYInput", "ScaleZInput" })
            {
                var input = (DraggableNumberBox)editor.FindName(name);
                var fill = (Border)input.FindName("Progress");
                var track = (Grid)input.FindName("DragArea");
                if (input.SnapDragValue(-50, false) != 0 || input.SnapDragValue(250, true) != 200 ||
                    input.Value != 1 || Math.Abs(fill.ActualWidth - track.ActualWidth / 2) > 1)
                    throw new InvalidOperationException($"{name} should show 100% halfway through the 0–200% slider.");

                input.Value = -0.5;
                root.UpdateLayout();
                if (input.Minimum > -0.5 || input.Value != -0.5 || fill.ActualWidth != 0)
                    throw new InvalidOperationException($"{name} should retain a negative scale with an empty slider.");
                input.Value = 1;
                root.UpdateLayout();
            }

            foreach (var name in new[] { "RotationXInput", "RotationYInput", "RotationInput" })
            {
                var input = (DraggableNumberBox)editor.FindName(name);
                var fill = (Border)input.FindName("Progress");
                var track = (Grid)input.FindName("DragArea");
                var previous = input.Value;
                if (input.SnapDragValue(-720, false) != -360 || input.SnapDragValue(720, true) != 360)
                    throw new InvalidOperationException($"{name} drag range must be ±360°.");

                foreach (var angle in new[] { -720, -360, -180, 0, 180, 360, 720 })
                {
                    input.Value = angle;
                    root.UpdateLayout();
                    var fraction = Math.Clamp((angle + 360) / 720d, 0, 1);
                    if (input.Value != angle || Math.Abs(fill.ActualWidth - track.ActualWidth * fraction) > 1)
                        throw new InvalidOperationException($"{name} should keep {angle}° and show {fraction:P0} fill.");
                }
                input.Value = previous;
            }

            Point Map(double x, double y)
            {
                if (!SceneProjection.TryCapture(clock, root, out var mapped, out _))
                {
                    throw new InvalidOperationException("Invalid projected plane.");
                }

                return mapped.Map(new Point(x, y));
            }

            async Task VerifyPixelsAsync(string scenario)
            {
                await Task.Delay(80);
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(root);
                var pixels = (await bitmap.GetPixelsAsync()).ToArray();
                var accent = (SolidColorBrush)clock.Background;
                foreach (var x in new[] { -6, 6, 194, 206 })
                {
                    foreach (var y in new[] { -6, 6, 94, 106 })
                    {
                        var point = Map(x, y);
                        var px = (int)(point.X * bitmap.PixelWidth / root.ActualWidth);
                        var py = (int)(point.Y * bitmap.PixelHeight / root.ActualHeight);
                        var index = (py * bitmap.PixelWidth + px) * 4;
                        var color = accent.Color;
                        var inside = Math.Abs(pixels[index] - color.B) + Math.Abs(pixels[index + 1] - color.G)
                            + Math.Abs(pixels[index + 2] - color.R) < 25;
                        if (inside != (x is > 0 and < 200 && y is > 0 and < 100))
                        {
                            throw new InvalidOperationException($"{scenario} mismatch at ({x},{y}) -> {point}.");
                        }
                    }
                }
            }

            await VerifyPixelsAsync("Depth");
            var depthInput = (OhMyLockScreen.Shared.Controls.Editing.DraggableNumberBox)editor.FindName("TranslateZInput");
            projection.SetTemporaryValue(Transform3DFeatureSettings.TranslateZProperty, 0);
            await VerifyPixelsAsync("Temporary orthogonal depth");
            var temporaryWidth = Map(200, 0).X - Map(0, 0).X;
            if (depthInput.Value != 500 || Math.Abs(temporaryWidth - 200) > 0.1)
            {
                throw new InvalidOperationException($"Temporary depth must change the projection but not the editor input. "
                    + $"Input={depthInput.Value}, width={temporaryWidth}, base={projection.BaseValues.TranslateZ}, effective={projection.TranslateZ}");
            }

            projection.SetTemporaryValue(TransformSettingsBase.RotationProperty, 90);
            if (!SceneProjection.TryCapture(clock, root, out _, out var outer))
            {
                throw new InvalidOperationException("Cannot capture the temporarily rotated object.");
            }
            var axes = TransformHandleLayout.Create(TransformHandleMode.Translate, projection, 200, 100, outer);
            var before = Map(100, 50);
            var drag = new TransformAxisDrag(projection, axes, TransformAxis.X, axes.Origin);
            drag.Update(new Point(axes.Origin.X, axes.Origin.Y + 15), false);
            await VerifyPixelsAsync("Translation along the temporarily rotated X axis");
            var after = Map(100, 50);
            if (Math.Abs(after.X - before.X) > 0.1 || Math.Abs(after.Y - before.Y - 15) > 0.1
                || projection.BaseValues.Rotation != 0)
            {
                throw new InvalidOperationException($"Dragging the visible X axis down moved the center from {before} to {after}.");
            }
            projection.ClearTemporaryValue(TransformSettingsBase.RotationProperty);
            projection.TranslateY = 0;

            depthInput.Value = double.NaN;
            await Task.Delay(80);
            if (projection.BaseValues.TranslateZ != 500)
            {
                throw new InvalidOperationException("Clearing the depth field overwrote its base value.");
            }
            depthInput.Value = 400;
            await Task.Delay(80);
            if (projection.TranslateZ != 0 || projection.BaseValues.TranslateZ != 400)
            {
                throw new InvalidOperationException("The depth input must edit the base value during an override.");
            }
            projection.ClearTemporaryValue(Transform3DFeatureSettings.TranslateZProperty);
            await Task.Delay(80);
            if (Math.Abs(Map(200, 0).X - Map(0, 0).X - 200 / 0.6) > 0.1)
            {
                throw new InvalidOperationException("The projection did not pick up the edited depth after clearing the override.");
            }

            projection.SetTemporaryValue(TransformSettingsBase.ScaleXProperty, 2);
            var scaleInput = (OhMyLockScreen.Shared.Controls.Editing.DraggableNumberBox)editor.FindName("ScaleXInput");
            scaleInput.Value = 3;
            await Task.Delay(80);
            if (projection.ScaleX != 2 || projection.BaseValues.ScaleX != 3 || projection.ScaleY != 3)
            {
                throw new InvalidOperationException("Linked scaling used temporary values instead of the original 1:1 base ratio.");
            }
            projection.ClearTemporaryValue(TransformSettingsBase.ScaleXProperty);
            projection.ScaleX = projection.ScaleY = 1;
            projection.TranslateZ = 500;
            await VerifyPixelsAsync("Restored depth and scale");

            var start = Map(0, 0);
            var width = Map(200, 0).X - start.X;
            var content = (Grid)root.FindName("ContentPanel");
            if (!SceneProjection.TryGetDragDepth(clock, root, start, out var depth)
                || !SceneProjection.TryCapture(content, root, out var dragPlane, out _, depth)
                || !dragPlane.TryInverse(out var toPanel)
                || Math.Abs(toPanel.Map(new Point(start.X + 80, start.Y)).X - toPanel.Map(start).X - 40) > 0.01)
            {
                throw new InvalidOperationException("Dragging at twice the magnification must halve the layout delta.");
            }

            flat.TranslateX = 100;
            await Task.Delay(100);
            var delta = Map(0, 0).X - start.X;
            flat.TranslateX = 0;
            projection.TranslateZ = 0;
            projection.RotationY = 45;
            cameraSettings.Depth = 320;
            await Task.Delay(200);
            var a = Map(0, 0);
            var b = Map(200, 0);
            var c = Map(200, 100);
            var d = Map(0, 100);
            await CaptureAsync(root, "transform3d.png");
            if (scroll.ScrollableHeight > 0)
            {
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
                await Task.Delay(150);
                await CaptureAsync(root, "transform3d-origin.png");
            }
            await VerifyPixelsAsync("Tilt");
            var details = $"width={width} dx={delta} corners={a} {b} {c} {d}";
            if (Math.Abs(width - 400) > 0.1 || Math.Abs(delta - 200) > 0.1
                || Math.Abs((d.Y - a.Y) - (c.Y - b.Y)) < 10
                || !SceneProjection.TryCapture(clock, root, out var plane, out _)
                || !plane.Contains(Map(100, 50), 200, 100))
            {
                throw new InvalidOperationException(details);
            }

            projection.RotationX = -26;
            projection.RotationY = 38;
            projection.Rotation = 32;
            projection.TranslateX = 44;
            projection.TranslateY = -22;
            projection.OriginX = 0.4;
            await Task.Delay(100);
            await CaptureAsync(editor, "transform-progress.png");
            if (!SceneProjection.TryCapture(clock, root, out _, out var tiltedOuter))
            {
                throw new InvalidOperationException("Cannot capture tilted plane.");
            }

            await VerifyPixelsAsync("Mixed rotation");
            projection.ScaleX = 0.8;
            projection.ScaleZ = 1.2;
            projection.OriginZ = 20;
            flat.Rotation = 17;
            await VerifyPixelsAsync("2D rotation, scale and non-zero pivot depth");
            flat.Rotation = 0;
            projection.ScaleX = projection.ScaleZ = 1;
            projection.OriginZ = 0;
            foreach (var (field, mode) in new[]
            {
                ("TranslateXInput", TransformHandleMode.Translate),
                ("TranslateYInput", TransformHandleMode.Translate),
                ("TranslateZInput", TransformHandleMode.Translate),
                ("RotationXInput", TransformHandleMode.Rotate),
                ("RotationYInput", TransformHandleMode.Rotate),
                ("RotationInput", TransformHandleMode.Rotate),
                ("ScaleXInput", TransformHandleMode.Scale),
                ("ScaleYInput", TransformHandleMode.Scale),
                ("ScaleZInput", TransformHandleMode.Scale),
                ("OriginXInput", TransformHandleMode.None)
            })
            {
                var input = (Control)editor.FindName(field);
                input.Focus(FocusState.Keyboard);
                await Task.Delay(120);
                if (editor.HandleMode != mode)
                {
                    throw new InvalidOperationException($"{field} expected {mode}, got {editor.HandleMode}");
                }

                handles.Visibility = mode == TransformHandleMode.None ? Visibility.Collapsed : Visibility.Visible;
                if (mode != TransformHandleMode.None && handles.Layout.Mode != mode)
                {
                    var layout = TransformHandleLayout.Create(mode, projection, 200, 100, tiltedOuter);
                    handles.Update(layout);
                    var pivot = Map(80, 50);
                    if (double.Hypot(layout.Origin.X - pivot.X, layout.Origin.Y - pivot.Y) > 0.1)
                    {
                        throw new InvalidOperationException("3D handles detached from the object pivot.");
                    }
                    await Task.Delay(100);
                    foreach (var axis in Enum.GetValues<TransformAxis>())
                    {
                        var label = (Border)handles.FindName($"Label{axis}");
                        var center = label.TransformToVisual(null).TransformPoint(new Point(label.Width / 2, label.Height / 2));
                        var hit = VisualTreeHelper.FindElementsInHostCoordinates(center, root)
                            .OfType<FrameworkElement>().FirstOrDefault(element => element.Tag is string);
                        if (hit != label || label.AllowFocusOnInteraction)
                        {
                            throw new InvalidOperationException($"{mode} {axis} is not an accessible drag target.");
                        }
                    }

                    await CaptureAsync(root, $"transform3d-{mode}.png");
                    await CaptureAsync(handles, $"handles-{mode}-tilted.png");

                    // 保持输入框焦点不变，只改变对象姿态，检查已显示的手柄会重投影。
                    projection.RotationX = projection.RotationY = projection.Rotation = 0;
                    projection.TranslateX = projection.TranslateY = 0;
                    projection.OriginX = 0.5;
                    await Task.Delay(80);
                    if (!SceneProjection.TryCapture(clock, root, out _, out var frontOuter))
                    {
                        throw new InvalidOperationException("Missing front-facing transform.");
                    }

                    var upright = TransformHandleLayout.Create(mode, projection, 200, 100, frontOuter);
                    handles.Update(upright);
                    await Task.Delay(80);
                    await CaptureAsync(handles, $"handles-{mode}-front.png");
                    var localX = mode == TransformHandleMode.Rotate ? upright.Z.At(0) : upright.X.Tip;
                    var tiltedX = mode == TransformHandleMode.Rotate ? layout.Z.At(0) : layout.X.Tip;
                    if (Math.Abs(localX.Y) > 0.1 || Math.Abs(tiltedX.Y) < 10 || upright.Origin == layout.Origin)
                    {
                        throw new InvalidOperationException($"{mode} handles did not follow the changing pose.");
                    }

                    projection.RotationX = -26;
                    projection.RotationY = 38;
                    projection.Rotation = 32;
                    projection.TranslateX = 44;
                    projection.TranslateY = -22;
                    projection.OriginX = 0.4;
                    handles.Update(layout);
                }
            }

            projection.RotationX = 0;
            projection.RotationY = 45;
            projection.Rotation = 0;
            projection.TranslateX = 0;
            projection.TranslateY = 0;
            projection.OriginX = 0.5;
            camera.Detach();
            await Task.Delay(100);
            if (Math.Abs(Map(0, 100).Y - Map(0, 0).Y - 100) > 0.1)
            {
                throw new InvalidOperationException("Orthographic projection failed.");
            }

            await VerifyPixelsAsync("Orthographic");
            camera.Attach(cameraHost);
            using var parent = new Transform3DFeature();
            parent.SetSettings(new Transform3DFeatureSettings { RotationX = 20 });
            parent.Attach(cameraHost);
            await Task.Delay(100);
            var middle = Map(100, 50);
            if (!SceneProjection.TryCapture(clock, root, out var nested, out _)
                || !nested.Contains(middle, 200, 100)
                || Math.Abs(nested.Map(new Point(100, 50)).Y - middle.Y) > 0.1)
            {
                throw new InvalidOperationException("Nested projection failed.");
            }

            cameraSettings.OffsetX = 30;
            cameraSettings.OffsetY = -25;
            await VerifyPixelsAsync("Offset camera inside rotated parent");
            projection.RotationY = 0;
            parent.Settings.TranslateZ = 180;
            await VerifyPixelsAsync("Host is outside its own camera");
            projection.RotationY = 45;
            parent.Settings.TranslateZ = 0;
            layer.Transform3D = new PerspectiveTransform3D { Depth = 1500 };
            await VerifyPixelsAsync("Nested cameras");
            layer.ClearValue(UIElement.Transform3DProperty);
            parent.Detach();
            camera.Detach();
            parent.Attach(cameraHost);
            camera.Attach(cameraHost);
            await VerifyPixelsAsync("Reattached camera and transform");
            parent.Detach();
            three.Detach();
            editor.SetSettings(flat);
            flat.Rotation = 15;
            ((Control)editor.FindName("ScaleXInput")).Focus(FocusState.Keyboard);
            await Task.Delay(150);
            await CaptureAsync(root, "transform2d.png");
            if (clock.Transform3D != null || editor.Values?.Is3D != false
                || editor.Values.Rotation != 15 || clock.RenderTransform == null
                || editor.HandleMode != TransformHandleMode.None || !editor.IsScaleFieldFocused)
            {
                throw new InvalidOperationException($"2D editor changed after detaching 3D. Rotation={editor.Values?.Rotation}, " +
                    $"mode={editor.HandleMode}, scaleFocus={editor.IsScaleFieldFocused}, 3D={editor.Values?.Is3D}.");
            }

            File.WriteAllText(report, "PASS " + details + " transform slider fills, temporary depth, rotated X drag, linked base scale, pixel alignment, depth drag, orthographic, nested, reattached, 9 axis fields and labels, 2D");
        }
        catch (Exception exception)
        {
            File.WriteAllText(report, "FAIL " + exception);
        }
        finally
        {
            Exit();
        }
    }
}

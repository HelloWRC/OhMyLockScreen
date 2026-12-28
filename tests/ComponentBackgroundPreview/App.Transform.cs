using OhMyLockScreen.Controls.Editor;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Services.Features.Layout;
using OhMyLockScreen.Services.Scene;
using Windows.Foundation;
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

            Point Map(double x, double y) => clock.TransformToVisual(root).TransformPoint(new Point(x, y));
            var start = Map(0, 0);
            var width = Map(200, 0).X - start.X;
            flat.TranslateX = 100;
            await Task.Delay(100);
            var delta = Map(0, 0).X - start.X;
            flat.TranslateX = 0;
            projection.TranslateZ = 0;
            projection.RotationY = 45;
            projection.PerspectiveDistance = 320;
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
            var details = $"width={width} dx={delta} corners={a} {b} {c} {d}";
            if (Math.Abs(width - 400) > 0.1 || Math.Abs(delta - 100) > 0.1
                || Math.Abs((d.Y - a.Y) - (c.Y - b.Y)) < 10
                || !ScenePlane.TryCapture(clock.TransformToVisual(root), 200, 100, out var plane)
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
            if (!ScenePlane.TryCapture(clock.TransformToVisual(root), 200, 100, out var tilted))
            {
                throw new InvalidOperationException("Cannot capture tilted plane.");
            }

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
                ("SkewXInput", TransformHandleMode.None)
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
                    var layout = TransformHandleLayout.Create(mode, projection, 200, 100, tilted);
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
                    if (!ScenePlane.TryCapture(clock.TransformToVisual(root), 200, 100, out var front))
                    {
                        throw new InvalidOperationException("Missing front-facing transform.");
                    }

                    var upright = TransformHandleLayout.Create(mode, projection, 200, 100, front);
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
            projection.IsPerspectiveEnabled = false;
            await Task.Delay(100);
            if (Math.Abs(Map(0, 100).Y - Map(0, 0).Y - 100) > 0.1)
            {
                throw new InvalidOperationException("Orthographic projection failed.");
            }

            projection.IsPerspectiveEnabled = true;
            using var parent = new Transform3DFeature();
            parent.SetSettings(new Transform3DFeatureSettings { RotationX = 20 });
            parent.Attach(layer);
            await Task.Delay(100);
            var middle = Map(100, 50);
            if (!ScenePlane.TryCapture(clock.TransformToVisual(root), 200, 100, out var nested)
                || !nested.Contains(middle, 200, 100)
                || Math.Abs(nested.Map(new Point(100, 50)).Y - middle.Y) > 0.1)
            {
                throw new InvalidOperationException("Nested projection failed.");
            }

            parent.Detach();
            three.Detach();
            editor.SetSettings(flat);
            flat.Rotation = 15;
            ((Control)editor.FindName("ScaleXInput")).Focus(FocusState.Keyboard);
            await Task.Delay(150);
            await CaptureAsync(root, "transform2d.png");
            if (clock.Projection != null || editor.Values?.Is3D != false
                || editor.Values.Rotation != 15 || clock.RenderTransform == null
                || editor.HandleMode != TransformHandleMode.None || !editor.IsScaleFieldFocused)
            {
                throw new InvalidOperationException("2D editor or transform changed after detaching 3D.");
            }

            File.WriteAllText(report, "PASS " + details + " orthographic, nested, 9 axis fields and labels, 2D");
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

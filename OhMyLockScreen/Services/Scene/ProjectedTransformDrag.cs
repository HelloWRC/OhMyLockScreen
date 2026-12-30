using System.Numerics;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Shared.Helpers.UI;
using Windows.Foundation;
using static OhMyLockScreen.Services.Scene.SceneTransformEditing;

namespace OhMyLockScreen.Services.Scene;

internal sealed class ProjectedTransformDrag
{
    private readonly double _width;
    private readonly double _height;
    private readonly Point _pivot;
    private readonly Point _pivotOffset;
    private readonly Point _cornerOffset;
    private readonly Vector3 _translation;
    private readonly Matrix4x4 _linear;
    private readonly ScenePlane _inputToViewport;
    private readonly ScenePlane _viewportToInput;
    private readonly ScenePlane _viewportToOuter;
    private readonly ScaleDragState _scale;
    private RotateDragState _rotation;

    private ProjectedTransformDrag(TransformSettingsBase settings, double width, double height,
        ScenePlane inputToViewport, ScenePlane viewportToInput, ScenePlane viewportToOuter,
        Point corner, Point pointer)
    {
        _width = width;
        _height = height;
        _inputToViewport = inputToViewport;
        _viewportToInput = viewportToInput;
        _viewportToOuter = viewportToOuter;
        var values = settings.BaseValues;
        _pivot = new Point(values.OriginX * width, values.OriginY * height);
        var pivotViewport = inputToViewport.Map(_pivot);
        var cornerViewport = inputToViewport.Map(corner);
        _pivotOffset = new Point(pivotViewport.X - pointer.X, pivotViewport.Y - pointer.Y);
        _cornerOffset = new Point(cornerViewport.X - pointer.X, cornerViewport.Y - pointer.Y);
        var projection = values as Transform3DFeatureSettings.BaseValueView;
        _translation = new Vector3((float)values.TranslateX, (float)values.TranslateY, (float)(projection?.TranslateZ ?? 0));
        _linear = projection != null ? SceneProjection.BaseLinearPose(projection).Linear : ScenePlane.From(BuildBaseLinear(values)).Matrix;
        _scale = new ScaleDragState(values.ScaleX, values.ScaleY, values.FlipHorizontal, values.FlipVertical,
            corner.X - _pivot.X, corner.Y - _pivot.Y, pivotViewport, _cornerOffset, BrushEditorMatrix.Identity);

        // 旋转角度以画布上可见的原点为准，原点拖动和缩放仍从基础值开始。
        var rotationPivot = inputToViewport.Map(new Point(settings.OriginX * width, settings.OriginY * height));
        var center = viewportToOuter.Map(rotationPivot);
        var start = viewportToOuter.Map(pointer);
        var dx = start.X - center.X;
        var dy = start.Y - center.Y;
        _rotation = new RotateDragState(values.Rotation, BrushEditorMatrix.Identity, center,
            double.Hypot(dx, dy) >= RotateMinPivotDistancePx, Math.Atan2(dy, dx), 0);
    }

    internal static ProjectedTransformDrag? Begin(TransformSettingsBase settings, Transform3DFeatureSettings? projection,
        double width, double height, ScenePlane targetToViewport, ResizeCorner corner, Point pointer)
    {
        // 二维变换作用于三维姿态的 XY 坐标，三维变换以组件原始平面为输入。
        var input = InputPlane(settings, projection, width, height);
        var self = settings is Transform3DFeatureSettings three
            ? ScenePlane.Flatten(SceneProjection.Create(three, width, height))
            : ScenePlane.From(BuildSelfMatrix(settings, width, height));
        if (!input.TryInverse(out var inverseInput) || !targetToViewport.TryInverse(out var viewportToTarget))
        {
            return null;
        }

        var viewportToInput = viewportToTarget.Then(input);
        var localCorner = new Point(corner is ResizeCorner.TopLeft or ResizeCorner.BottomLeft ? 0 : width,
            corner is ResizeCorner.TopLeft or ResizeCorner.TopRight ? 0 : height);
        return new ProjectedTransformDrag(settings, width, height, inverseInput.Then(targetToViewport),
            viewportToInput, viewportToInput.Then(self), input.Map(localCorner), pointer);
    }

    internal static ScenePlane InputPlane(TransformSettingsBase? settings, Transform3DFeatureSettings? projection,
        double width, double height) =>
        settings is not (null or Transform3DFeatureSettings) && projection != null
            ? ScenePlane.Flatten(SceneProjection.Create(projection, width, height))
            : ScenePlane.Identity;

    internal void Rotate(TransformSettingsBase settings, Point point, bool snap)
        => UpdateRotateDrag(ref _rotation, settings, _viewportToOuter.Map(point), snap);

    internal void Scale(TransformSettingsBase settings, Point point, bool toggleLock)
    {
        var local = _viewportToInput.Map(new Point(point.X + _cornerOffset.X, point.Y + _cornerOffset.Y));
        var u = (local.X - _pivot.X) * _scale.StartScaleX * (_scale.FlipHorizontal ? -1 : 1);
        var v = (local.Y - _pivot.Y) * _scale.StartScaleY * (_scale.FlipVertical ? -1 : 1);
        ApplyScale(_scale, settings, u, v, toggleLock);
    }

    internal void MoveOrigin(TransformSettingsBase settings, Point point, bool bypassSnap)
    {
        var desired = new Point(point.X + _pivotOffset.X, point.Y + _pivotOffset.Y);
        var local = _viewportToInput.Map(desired);
        if (!double.IsFinite(local.X) || !double.IsFinite(local.Y))
        {
            return;
        }

        var x = local.X / _width;
        var y = local.Y / _height;
        if (!bypassSnap && TryFindNearestSnapAnchor(desired,
            (u, v) => _inputToViewport.Map(new Point(u * _width, v * _height)), out var snapX, out var snapY))
        {
            x = snapX;
            y = snapY;
        }

        x = Math.Round(Math.Clamp(x, MinOrigin, MaxOrigin), 3);
        y = Math.Round(Math.Clamp(y, MinOrigin, MaxOrigin), 3);
        // 在透视除法之前补偿三个方向的平移，否则原点拖动会改变画面的深度。
        var delta = new Vector3((float)(_pivot.X - x * _width), (float)(_pivot.Y - y * _height), 0);
        var offset = _translation + delta - Vector3.TransformNormal(delta, _linear);
        settings.OriginX = x;
        settings.OriginY = y;
        settings.TranslateX = Math.Round(Math.Clamp(offset.X, MinTranslate, MaxTranslate), 3);
        settings.TranslateY = Math.Round(Math.Clamp(offset.Y, MinTranslate, MaxTranslate), 3);
        if (settings is Transform3DFeatureSettings projection)
        {
            projection.TranslateZ = Math.Round(Math.Clamp(offset.Z, MinTranslate, MaxTranslate), 3);
        }
    }
}

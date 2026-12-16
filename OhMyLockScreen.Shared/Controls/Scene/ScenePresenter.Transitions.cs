using System.Numerics;
using Windows.UI.Composition;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Hosting;

namespace OhMyLockScreen.Shared.Controls.Scene;

public sealed partial class ScenePresenter : ISceneTransitionHost
{
    private const string TransitionViewportSizeProperty = "ViewportSize";
    private const string TransitionExitProgressProperty = "ExitProgress";
    private const string LayerTransitionProgressProperty = "Progress";
    private const string LayerTranslateXRatioProperty = "TranslateXRatio";
    private const string LayerTranslateYRatioProperty = "TranslateYRatio";
    private const string LayerScaleDeltaProperty = "ScaleDelta";

    private enum EntranceState
    {
        Idle,
        Prepared,
        Playing
    }

    /// <summary>供子图层接入的锁屏进场与退场过渡宿主。</summary>
    public ISceneTransitionHost TransitionHost => this;

    private readonly List<LayerTransitionRegistration> _layerTransitions = [];
    private TransitionMotion _backgroundEntrance = null!;

    private Compositor? _transitionCompositor;
    private CompositionPropertySet? _sceneTransitionProps;
    private CubicBezierEasingFunction? _transitionEaseOutEasing;
    private ExpressionAnimation? _transitionCenterPointExpression;
    private CompositionScopedBatch? _entranceBatch;

    private EntranceState _entranceState;
    private int _entranceGeneration;
    private bool _exitTransitionsAttached;
    private double _exitProgress;

    internal bool HasCustomExitAnimation
    {
        get
        {
            foreach (var entry in _layerTransitions)
            {
                if (!entry.Spec.UsesDefaultExitMotion)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private void InitializeTransitions()
    {
        _backgroundEntrance = new TransitionMotion(BackgroundViewport);
    }

    ISceneTransitionRegistration ISceneTransitionHost.Register(UIElement target, LayerTransitionSpec spec)
    {
        ArgumentNullException.ThrowIfNull(target);

        var registration = new LayerTransitionRegistration(
            this,
            new TransitionMotion(target),
            LayerTransitionMath.Normalize(spec));
        _layerTransitions.Add(registration);

        if (IsActive && !IsEditing)
        {
            if (_exitTransitionsAttached || (IsDismissing && HasCustomExitAnimation))
            {
                AttachExitTransitions();
            }
            else if (_entranceState == EntranceState.Prepared && EnsureTransitionComposition())
            {
                registration.Motion.PrepareEntrance(
                    _transitionCompositor!,
                    _sceneTransitionProps!,
                    _transitionCenterPointExpression!,
                    registration.Spec);
            }
            else if (_entranceState == EntranceState.Playing && EnsureTransitionComposition())
            {
                registration.Motion.StartEntrance(
                    _transitionCompositor!,
                    _sceneTransitionProps!,
                    _transitionCenterPointExpression!,
                    _transitionEaseOutEasing!,
                    registration.Spec);
            }
        }

        return registration;
    }

    /// <summary>在场景首帧呈现前准备锁屏黑幕与默认/自定义进场起始姿态。</summary>
    public void PrepareEntranceAnimation()
    {
        if (IsEditing || IsDismissing)
        {
            return;
        }

        DetachEntranceBatch();
        ++_entranceGeneration;
        _entranceState = EntranceState.Prepared;

        EntranceCurtain.Visibility = Visibility.Visible;
        EntranceCurtain.Opacity = 1;

        if (!EnsureTransitionComposition())
        {
            return;
        }

        SyncTransitionViewportSize();
        var curtainVisual = ElementCompositionPreview.GetElementVisual(EntranceCurtain);
        curtainVisual.StopAnimation(nameof(Visual.Opacity));
        curtainVisual.Opacity = 1f;

        _backgroundEntrance.PrepareEntrance(
            _transitionCompositor!,
            _sceneTransitionProps!,
            _transitionCenterPointExpression!,
            LayerTransitionSpec.Default);

        foreach (var entry in _layerTransitions)
        {
            entry.Motion.PrepareEntrance(
                _transitionCompositor!,
                _sceneTransitionProps!,
                _transitionCenterPointExpression!,
                entry.Spec);
        }
    }

    /// <summary>播放锁屏进场动画（场景级黑幕渐隐 + 背景与各图层独立进场动效）。</summary>
    public void PlayEntranceAnimation()
    {
        if (IsEditing || IsDismissing)
        {
            CancelEntranceAnimation();
            return;
        }

        if (_entranceState == EntranceState.Idle)
        {
            PrepareEntranceAnimation();
        }

        if (_entranceState != EntranceState.Prepared)
        {
            return;
        }

        if (!EnsureTransitionComposition())
        {
            CancelEntranceAnimation();
            return;
        }

        SyncTransitionViewportSize();
        _entranceState = EntranceState.Playing;
        var generation = _entranceGeneration;

        DetachEntranceBatch();
        var compositor = _transitionCompositor!;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        _entranceBatch = batch;

        var curtainVisual = ElementCompositionPreview.GetElementVisual(EntranceCurtain);
        curtainVisual.StopAnimation(nameof(Visual.Opacity));
        curtainVisual.Opacity = 1f;
        using (var curtainFade = compositor.CreateScalarKeyFrameAnimation())
        {
            curtainFade.Duration = TimeSpan.FromMilliseconds(LayerTransitionMath.DefaultEntranceDurationMs);
            curtainFade.InsertKeyFrame(0f, 1f);
            curtainFade.InsertKeyFrame(1f, 0f, _transitionEaseOutEasing);
            curtainVisual.StartAnimation(nameof(Visual.Opacity), curtainFade);
        }

        _backgroundEntrance.StartEntrance(
            compositor,
            _sceneTransitionProps!,
            _transitionCenterPointExpression!,
            _transitionEaseOutEasing!,
            LayerTransitionSpec.Default);

        foreach (var entry in _layerTransitions)
        {
            entry.Motion.StartEntrance(
                compositor,
                _sceneTransitionProps!,
                _transitionCenterPointExpression!,
                _transitionEaseOutEasing!,
                entry.Spec);
        }

        batch.Completed += (_, _) => OnEntranceBatchCompleted(generation, batch);
        batch.End();
    }

    /// <summary>立即取消进场动画并隐藏黑幕，确保退场或页面卸载不受阻挡。</summary>
    public void CancelEntranceAnimation()
    {
        if (_entranceState == EntranceState.Idle && EntranceCurtain.Visibility == Visibility.Collapsed)
        {
            return;
        }

        ++_entranceGeneration;
        _entranceState = EntranceState.Idle;
        DetachEntranceBatch();

        ResetEntranceCurtain();
        _backgroundEntrance.Detach(resetVisual: true);

        if (!_exitTransitionsAttached)
        {
            foreach (var entry in _layerTransitions)
            {
                entry.Motion.Detach(resetVisual: true);
            }
        }
    }

    private void OnEntranceBatchCompleted(int generation, CompositionScopedBatch batch)
    {
        if (ReferenceEquals(_entranceBatch, batch))
        {
            _entranceBatch = null;
        }

        batch.Dispose();
        if (generation != _entranceGeneration || _entranceState != EntranceState.Playing)
        {
            return;
        }

        _entranceState = EntranceState.Idle;
        ResetEntranceCurtain();
        _backgroundEntrance.Detach(resetVisual: true);
        if (!_exitTransitionsAttached)
        {
            foreach (var entry in _layerTransitions)
            {
                entry.Motion.Detach(resetVisual: true);
            }
        }
    }

    private void ResetEntranceCurtain()
    {
        var curtainVisual = ElementCompositionPreview.GetElementVisual(EntranceCurtain);
        curtainVisual.StopAnimation(nameof(Visual.Opacity));
        curtainVisual.Opacity = 1f;
        EntranceCurtain.Opacity = 0;
        EntranceCurtain.Visibility = Visibility.Collapsed;
    }

    private void DetachEntranceBatch()
    {
        var batch = _entranceBatch;
        _entranceBatch = null;
        batch?.Dispose();
    }

    private void AttachExitTransitions()
    {
        if (!HasCustomExitAnimation)
        {
            DetachExitTransitions();
            return;
        }

        if (!EnsureTransitionComposition())
        {
            return;
        }

        SyncTransitionViewportSize();
        _exitTransitionsAttached = true;
        foreach (var entry in _layerTransitions)
        {
            entry.Motion.AttachExit(
                _transitionCompositor!,
                _sceneTransitionProps!,
                _transitionCenterPointExpression!,
                entry.Spec);
        }
    }

    private void DetachExitTransitions()
    {
        if (!_exitTransitionsAttached)
        {
            return;
        }

        _exitTransitionsAttached = false;
        _exitProgress = 0;
        if (_sceneTransitionProps != null)
        {
            _sceneTransitionProps.StopAnimation(TransitionExitProgressProperty);
            _sceneTransitionProps.InsertScalar(TransitionExitProgressProperty, 0f);
        }

        foreach (var entry in _layerTransitions)
        {
            entry.Motion.Detach(resetVisual: true);
        }
    }

    private void SyncExitProgress(double progress)
    {
        var clamped = Math.Clamp(progress, 0, 1);
        _exitProgress = clamped;

        if (!HasCustomExitAnimation)
        {
            DetachExitTransitions();
            return;
        }

        if (clamped > 0 || IsDismissing || _exitTransitionsAttached)
        {
            AttachExitTransitions();
            if (_sceneTransitionProps != null)
            {
                _sceneTransitionProps.StopAnimation(TransitionExitProgressProperty);
                _sceneTransitionProps.InsertScalar(TransitionExitProgressProperty, (float)clamped);
            }
        }
    }

    private void StartExitProgressAnimation(double fromProgress)
    {
        if (!HasCustomExitAnimation)
        {
            return;
        }

        AttachExitTransitions();
        if (_sceneTransitionProps == null || _transitionCompositor == null || _transitionEaseOutEasing == null)
        {
            return;
        }

        var clampedFrom = (float)Math.Clamp(fromProgress, 0, 1);
        _exitProgress = clampedFrom;
        using var animation = _transitionCompositor.CreateScalarKeyFrameAnimation();
        animation.Duration = UnlockDuration;
        animation.InsertKeyFrame(0f, clampedFrom);
        animation.InsertKeyFrame(1f, 1f, _transitionEaseOutEasing);
        _sceneTransitionProps.StartAnimation(TransitionExitProgressProperty, animation);
    }

    private void StopExitProgressAnimation()
    {
        if (_sceneTransitionProps == null)
        {
            return;
        }

        _sceneTransitionProps.StopAnimation(TransitionExitProgressProperty);
        _sceneTransitionProps.InsertScalar(TransitionExitProgressProperty, (float)_exitProgress);
    }

    private void DetachTransitionComposition()
    {
        CancelEntranceAnimation();
        DetachExitTransitions();
        _backgroundEntrance.Detach(resetVisual: true);
        foreach (var entry in _layerTransitions)
        {
            entry.Motion.Detach(resetVisual: true);
        }

        ReleaseTransitionResources();
    }

    private bool EnsureTransitionComposition()
    {
        var visual = ElementCompositionPreview.GetElementVisual(SceneRoot);
        var compositor = visual.Compositor;
        if (ReferenceEquals(_transitionCompositor, compositor)
            && _sceneTransitionProps != null
            && _transitionEaseOutEasing != null
            && _transitionCenterPointExpression != null)
        {
            return true;
        }

        _backgroundEntrance.Detach(resetVisual: true);
        foreach (var entry in _layerTransitions)
        {
            entry.Motion.Detach(resetVisual: true);
        }

        ReleaseTransitionResources();

        _transitionCompositor = compositor;
        _sceneTransitionProps = compositor.CreatePropertySet();
        _sceneTransitionProps.InsertVector2(TransitionViewportSizeProperty, GetTransitionViewportSize());
        _sceneTransitionProps.InsertScalar(TransitionExitProgressProperty, (float)_exitProgress);
        _transitionEaseOutEasing = compositor.CreateCubicBezierEasingFunction(
            LayerTransitionMath.EaseOutControlPoint1,
            LayerTransitionMath.EaseOutControlPoint2);
        _transitionCenterPointExpression = compositor.CreateExpressionAnimation(
            "Vector3(this.Target.Size.X * 0.5, this.Target.Size.Y * 0.5, 0)");
        return true;
    }

    private void ReleaseTransitionResources()
    {
        DetachEntranceBatch();
        _transitionCenterPointExpression?.Dispose();
        _transitionCenterPointExpression = null;
        _transitionEaseOutEasing?.Dispose();
        _transitionEaseOutEasing = null;
        _sceneTransitionProps?.Dispose();
        _sceneTransitionProps = null;
        _transitionCompositor = null;
    }

    private Vector2 GetTransitionViewportSize()
    {
        var width = BackgroundViewport.ActualWidth > 0 ? BackgroundViewport.ActualWidth : ActualWidth;
        var height = BackgroundViewport.ActualHeight > 0 ? BackgroundViewport.ActualHeight : ActualHeight;
        return new Vector2((float)Math.Max(0, width), (float)Math.Max(0, height));
    }

    private void SyncTransitionViewportSize()
    {
        if (_sceneTransitionProps == null)
        {
            return;
        }

        _sceneTransitionProps.InsertVector2(TransitionViewportSizeProperty, GetTransitionViewportSize());
    }

    private void UpdateLayerTransitionSpec(LayerTransitionRegistration registration)
    {
        if (!IsActive || IsEditing)
        {
            return;
        }

        if (_exitTransitionsAttached || (IsDismissing && HasCustomExitAnimation))
        {
            AttachExitTransitions();
        }
        else if (_entranceState == EntranceState.Prepared && EnsureTransitionComposition())
        {
            registration.Motion.PrepareEntrance(
                _transitionCompositor!,
                _sceneTransitionProps!,
                _transitionCenterPointExpression!,
                registration.Spec);
        }
    }

    private void UnregisterLayerTransition(LayerTransitionRegistration registration)
    {
        if (!_layerTransitions.Remove(registration))
        {
            return;
        }

        registration.Motion.Detach(resetVisual: true);
        if (_exitTransitionsAttached && !HasCustomExitAnimation)
        {
            DetachExitTransitions();
        }
    }

    private sealed class LayerTransitionRegistration(
        ScenePresenter owner,
        TransitionMotion motion,
        LayerTransitionSpec spec) : ISceneTransitionRegistration
    {
        private bool _disposed;

        public TransitionMotion Motion { get; } = motion;

        public LayerTransitionSpec Spec { get; private set; } = spec;

        public void UpdateSpec(LayerTransitionSpec spec)
        {
            if (_disposed)
            {
                return;
            }

            var normalized = LayerTransitionMath.Normalize(spec);
            if (Spec == normalized)
            {
                return;
            }

            Spec = normalized;
            owner.UpdateLayerTransitionSpec(this);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner.UnregisterLayerTransition(this);
        }
    }

    private sealed class TransitionMotion(UIElement target)
    {
        private const string EntranceTranslationExpressionText =
            "Vector3(scene.ViewportSize.X * layer.TranslateXRatio * layer.Progress, " +
            "scene.ViewportSize.Y * layer.TranslateYRatio * layer.Progress, 0)";

        private const string EntranceScaleExpressionText =
            "Vector3(1 + layer.ScaleDelta * layer.Progress, 1 + layer.ScaleDelta * layer.Progress, 1)";

        private const string ExitTranslationExpressionText =
            "Vector3(scene.ViewportSize.X * layer.TranslateXRatio * scene.ExitProgress, " +
            "scene.ViewportSize.Y * layer.TranslateYRatio * scene.ExitProgress, 0)";

        private const string ExitScaleExpressionText =
            "Vector3(1 + layer.ScaleDelta * scene.ExitProgress, 1 + layer.ScaleDelta * scene.ExitProgress, 1)";

        private Compositor? _compositor;
        private CompositionPropertySet? _layerProps;
        private ExpressionAnimation? _translationExpr;
        private ExpressionAnimation? _scaleExpr;
        private bool _attached;
        private bool _isExitMode;

        public void PrepareEntrance(
            Compositor compositor,
            CompositionPropertySet sceneProps,
            ExpressionAnimation centerPointExpr,
            LayerTransitionSpec spec)
        {
            var motion = LayerTransitionMath.ComputeEntranceMotion(spec);
            if (motion.IsIdentity)
            {
                Detach(resetVisual: true);
                return;
            }

            EnsureAttached(compositor, sceneProps, centerPointExpr, isExitMode: false);
            if (_layerProps == null)
            {
                return;
            }

            _layerProps.StopAnimation(LayerTransitionProgressProperty);
            _layerProps.InsertScalar(LayerTranslateXRatioProperty, motion.TranslateXRatio);
            _layerProps.InsertScalar(LayerTranslateYRatioProperty, motion.TranslateYRatio);
            _layerProps.InsertScalar(LayerScaleDeltaProperty, motion.ScaleDelta);
            _layerProps.InsertScalar(LayerTransitionProgressProperty, 1f);
        }

        public void StartEntrance(
            Compositor compositor,
            CompositionPropertySet sceneProps,
            ExpressionAnimation centerPointExpr,
            CubicBezierEasingFunction easing,
            LayerTransitionSpec spec)
        {
            var normalized = LayerTransitionMath.Normalize(spec);
            var motion = LayerTransitionMath.ComputeEntranceMotion(normalized);
            if (motion.IsIdentity)
            {
                Detach(resetVisual: true);
                return;
            }

            PrepareEntrance(compositor, sceneProps, centerPointExpr, normalized);
            if (_layerProps == null)
            {
                return;
            }

            using var progressAnimation = compositor.CreateScalarKeyFrameAnimation();
            progressAnimation.Duration = TimeSpan.FromMilliseconds(normalized.EntranceDurationMs);
            if (normalized.EntranceDelayMs > 0)
            {
                progressAnimation.DelayTime = TimeSpan.FromMilliseconds(normalized.EntranceDelayMs);
            }

            progressAnimation.InsertKeyFrame(0f, 1f);
            progressAnimation.InsertKeyFrame(1f, 0f, easing);
            _layerProps.StartAnimation(LayerTransitionProgressProperty, progressAnimation);
        }

        public void AttachExit(
            Compositor compositor,
            CompositionPropertySet sceneProps,
            ExpressionAnimation centerPointExpr,
            LayerTransitionSpec spec)
        {
            var motion = LayerTransitionMath.ComputeExitMotion(spec);
            if (motion.IsIdentity)
            {
                Detach(resetVisual: true);
                return;
            }

            EnsureAttached(compositor, sceneProps, centerPointExpr, isExitMode: true);
            if (_layerProps == null)
            {
                return;
            }

            _layerProps.StopAnimation(LayerTransitionProgressProperty);
            _layerProps.InsertScalar(LayerTranslateXRatioProperty, motion.TranslateXRatio);
            _layerProps.InsertScalar(LayerTranslateYRatioProperty, motion.TranslateYRatio);
            _layerProps.InsertScalar(LayerScaleDeltaProperty, motion.ScaleDelta);
        }

        public void Detach(bool resetVisual)
        {
            if (resetVisual && _attached)
            {
                var visual = ElementCompositionPreview.GetElementVisual(target);
                visual.StopAnimation(VisualTranslationProperty);
                visual.StopAnimation(VisualScaleProperty);
                visual.StopAnimation(VisualCenterPointProperty);
                visual.Properties.InsertVector3(VisualTranslationProperty, Vector3.Zero);
                visual.Scale = Vector3.One;
                visual.CenterPoint = Vector3.Zero;
            }

            if (_layerProps != null)
            {
                _layerProps.StopAnimation(LayerTransitionProgressProperty);
                _layerProps.Dispose();
                _layerProps = null;
            }

            _translationExpr?.Dispose();
            _translationExpr = null;
            _scaleExpr?.Dispose();
            _scaleExpr = null;
            _compositor = null;
            _attached = false;
            _isExitMode = false;
        }

        private void EnsureAttached(
            Compositor compositor,
            CompositionPropertySet sceneProps,
            ExpressionAnimation centerPointExpr,
            bool isExitMode)
        {
            if (_attached && ReferenceEquals(_compositor, compositor) && _isExitMode == isExitMode)
            {
                return;
            }

            Detach(resetVisual: true);

            ElementCompositionPreview.SetIsTranslationEnabled(target, true);
            var visual = ElementCompositionPreview.GetElementVisual(target);
            if (!ReferenceEquals(visual.Compositor, compositor))
            {
                return;
            }

            visual.Properties.InsertVector3(VisualTranslationProperty, Vector3.Zero);

            var layerProps = compositor.CreatePropertySet();
            layerProps.InsertScalar(LayerTransitionProgressProperty, 0f);
            layerProps.InsertScalar(LayerTranslateXRatioProperty, 0f);
            layerProps.InsertScalar(LayerTranslateYRatioProperty, 0f);
            layerProps.InsertScalar(LayerScaleDeltaProperty, 0f);

            var translationExpr = compositor.CreateExpressionAnimation(
                isExitMode ? ExitTranslationExpressionText : EntranceTranslationExpressionText);
            translationExpr.SetReferenceParameter("scene", sceneProps);
            translationExpr.SetReferenceParameter("layer", layerProps);

            var scaleExpr = compositor.CreateExpressionAnimation(
                isExitMode ? ExitScaleExpressionText : EntranceScaleExpressionText);
            if (isExitMode)
            {
                scaleExpr.SetReferenceParameter("scene", sceneProps);
            }

            scaleExpr.SetReferenceParameter("layer", layerProps);

            visual.StartAnimation(VisualTranslationProperty, translationExpr);
            visual.StartAnimation(VisualScaleProperty, scaleExpr);
            visual.StartAnimation(VisualCenterPointProperty, centerPointExpr);

            _compositor = compositor;
            _layerProps = layerProps;
            _translationExpr = translationExpr;
            _scaleExpr = scaleExpr;
            _attached = true;
            _isExitMode = isExitMode;
        }
    }
}

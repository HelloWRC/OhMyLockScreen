namespace OhMyLockScreen.Helpers.UI;

/// <summary>表示场景预览卡片点击交互的处理结果。</summary>
public enum ScenePreviewCardTapOutcome
{
    None,
    ExpandedByTouch,
    Activate
}

/// <summary>管理场景预览卡片在鼠标悬停、触摸展开、按压与菜单打开之间的交互状态。</summary>
public struct ScenePreviewCardInteractionState
{
    public bool IsPointerOver { get; private set; }
    public bool IsTouchExpanded { get; private set; }
    public bool IsPressed { get; private set; }
    public bool IsFlyoutOpen { get; private set; }

    public readonly bool IsExpanded => IsPointerOver || IsTouchExpanded || IsFlyoutOpen;

    // 仅在卡片处于展开态时才向弹簧动画提供按压状态，避免未展开时按压或滚动触发视觉变化。
    private readonly (bool Expanded, bool EffectivePressed) VisualSnapshot => (IsExpanded, IsExpanded && IsPressed);

    /// <summary>处理指针进入卡片事件，返回视觉展开或按压状态是否发生变化。</summary>
    public bool OnPointerEntered(bool isTouch)
    {
        if (isTouch)
        {
            return false;
        }

        var before = VisualSnapshot;
        IsPointerOver = true;
        IsTouchExpanded = false;
        return before != VisualSnapshot;
    }

    /// <summary>处理指针离开卡片事件，返回视觉展开或按压状态是否发生变化。</summary>
    public bool OnPointerExited(bool isTouch)
    {
        var before = VisualSnapshot;
        if (isTouch)
        {
            IsPressed = false;
        }
        else
        {
            IsPointerOver = false;
            IsPressed = false;
            IsTouchExpanded = false;
        }

        return before != VisualSnapshot;
    }

    /// <summary>处理指针按下卡片事件，返回视觉状态是否发生变化。</summary>
    public bool OnPointerPressed(bool isInsideActionButton)
    {
        if (isInsideActionButton)
        {
            return false;
        }

        var before = VisualSnapshot;
        IsPressed = true;
        return before != VisualSnapshot;
    }

    /// <summary>处理指针抬起或取消事件，返回视觉状态是否发生变化。</summary>
    public bool OnPointerReleasedOrCanceled()
    {
        var before = VisualSnapshot;
        IsPressed = false;
        return before != VisualSnapshot;
    }

    /// <summary>处理卡片点击事件，判断应先触摸展开还是立即激活场景。</summary>
    public ScenePreviewCardTapOutcome OnTapped(bool isTouch, bool isInsideActionButton)
    {
        if (isInsideActionButton)
        {
            return ScenePreviewCardTapOutcome.None;
        }

        if (isTouch && !IsExpanded)
        {
            IsTouchExpanded = true;
            IsPressed = false;
            return ScenePreviewCardTapOutcome.ExpandedByTouch;
        }

        return ScenePreviewCardTapOutcome.Activate;
    }

    /// <summary>处理卡片选项菜单打开事件，返回视觉状态是否发生变化。</summary>
    public bool OnFlyoutOpening()
    {
        var before = VisualSnapshot;
        IsFlyoutOpen = true;
        return before != VisualSnapshot;
    }

    /// <summary>处理卡片选项菜单关闭事件并清除触摸展开态，返回视觉状态是否发生变化。</summary>
    public bool OnFlyoutClosed()
    {
        var before = VisualSnapshot;
        IsFlyoutOpen = false;
        // 菜单 Popup 会截获外部点击并在菜单操作完成后继续停留，因此关闭时一并收起触摸展开态。
        IsTouchExpanded = false;
        return before != VisualSnapshot;
    }

    /// <summary>主动收起触摸展开态，返回视觉状态是否发生变化。</summary>
    public bool CollapseTouchExpansion()
    {
        if (!IsTouchExpanded)
        {
            return false;
        }

        var before = VisualSnapshot;
        IsTouchExpanded = false;
        if (!IsPointerOver)
        {
            IsPressed = false;
        }

        return before != VisualSnapshot;
    }

    /// <summary>在绑定项切换时清除瞬时按压与触摸展开态，保留鼠标悬停位置状态。</summary>
    public void OnItemChanged()
    {
        IsPressed = false;
        IsTouchExpanded = false;
    }

    /// <summary>重置所有交互状态。</summary>
    public void Reset()
    {
        IsPointerOver = false;
        IsTouchExpanded = false;
        IsPressed = false;
        IsFlyoutOpen = false;
    }

    /// <summary>为预览和测试设置指定悬停与按压状态。</summary>
    public void SetForTesting(bool isPointerOver, bool isPressed)
    {
        IsPointerOver = isPointerOver;
        IsTouchExpanded = false;
        IsPressed = isPressed;
    }
}

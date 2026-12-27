using System.Numerics;

namespace OhMyLockScreen.Shared.Controls.Scene;

/// <summary>为场景视差提供归一化偏移量（各分量范围 [-1, 1]）的输入源。</summary>
public interface IParallaxOffsetSource : IDisposable
{
    /// <summary>当前归一化偏移量（X 向右为正，Y 向下为正，范围 [-1, 1]）。</summary>
    Vector2 Offset { get; }

    /// <summary>归一化偏移量发生变化时触发。</summary>
    event EventHandler? OffsetChanged;

    /// <summary>重置输入源的瞬时偏移或基准状态。</summary>
    void Reset();
}

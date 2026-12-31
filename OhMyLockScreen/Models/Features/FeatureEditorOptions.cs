using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Shared.Controls.UI;
using Windows.UI.Text;
using Windows.UI.Xaml;

namespace OhMyLockScreen.Models.Features;

public sealed class BlendModesOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("正常", OpacityBlendMode.Normal),
        new("变暗", OpacityBlendMode.Darken),
        new("正片叠底", OpacityBlendMode.Multiply),
        new("颜色加深", OpacityBlendMode.ColorBurn),
        new("线性加深", OpacityBlendMode.LinearBurn),
        new("深色", OpacityBlendMode.DarkerColor),
        new("变亮", OpacityBlendMode.Lighten),
        new("滤色", OpacityBlendMode.Screen),
        new("颜色减淡", OpacityBlendMode.ColorDodge),
        new("线性减淡（添加）", OpacityBlendMode.LinearDodge),
        new("浅色", OpacityBlendMode.LighterColor),
        new("叠加", OpacityBlendMode.Overlay),
        new("柔光", OpacityBlendMode.SoftLight),
        new("强光", OpacityBlendMode.HardLight),
        new("亮光", OpacityBlendMode.VividLight),
        new("线性光", OpacityBlendMode.LinearLight),
        new("点光", OpacityBlendMode.PinLight),
        new("实色混合", OpacityBlendMode.HardMix),
        new("差值", OpacityBlendMode.Difference),
        new("排除", OpacityBlendMode.Exclusion),
        new("减去", OpacityBlendMode.Subtract),
        new("划分", OpacityBlendMode.Division)
    ];
}

public sealed class PositionsOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("内部", StrokePosition.Inside),
        new("中心", StrokePosition.Center),
        new("外部", StrokePosition.Outside)
    ];
}

public sealed class FontWeightsOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("极细 (100)", (ushort)100),
        new("特细 (200)", (ushort)200),
        new("细体 (300)", (ushort)300),
        new("半细 (350)", (ushort)350),
        new("常规 (400)", (ushort)400),
        new("中等 (500)", (ushort)500),
        new("半粗 (600)", (ushort)600),
        new("粗体 (700)", (ushort)700),
        new("特粗 (800)", (ushort)800),
        new("黑体 (900)", (ushort)900),
        new("特黑 (950)", (ushort)950)
    ];
}

public sealed class AlignmentsOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("左对齐", TextAlignment.Left),
        new("居中", TextAlignment.Center),
        new("右对齐", TextAlignment.Right),
        new("两端对齐", TextAlignment.Justify)
    ];
}

public sealed class FontStylesOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("常规", FontStyle.Normal),
        new("斜体", FontStyle.Italic),
        new("倾斜", FontStyle.Oblique)
    ];
}

public sealed class EntrancePresetsOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("缩小进入（默认）", LayerEntranceAnimationPreset.ZoomOut),
        new("放大进入", LayerEntranceAnimationPreset.ZoomIn),
        new("从下方滑入", LayerEntranceAnimationPreset.SlideUp),
        new("从上方滑入", LayerEntranceAnimationPreset.SlideDown),
        new("从右侧滑入", LayerEntranceAnimationPreset.SlideLeft),
        new("从左侧滑入", LayerEntranceAnimationPreset.SlideRight),
        new("无位移动效", LayerEntranceAnimationPreset.None)
    ];
}

public sealed class ExitPresetsOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("向上滑出（默认）", LayerExitAnimationPreset.SlideUp),
        new("向下滑出", LayerExitAnimationPreset.SlideDown),
        new("向左滑出", LayerExitAnimationPreset.SlideLeft),
        new("向右滑出", LayerExitAnimationPreset.SlideRight),
        new("缩小退场", LayerExitAnimationPreset.ZoomOut),
        new("放大退场", LayerExitAnimationPreset.ZoomIn),
        new("无位移动效", LayerExitAnimationPreset.None)
    ];
}

public sealed class ThemesOptions : IEditorOptionsProvider
{
    public IEnumerable<EditorOption> GetOptions(IManagedObject source, ManagedProperty property) =>
    [
        new("默认", ElementTheme.Default),
        new("浅色", ElementTheme.Light),
        new("深色", ElementTheme.Dark)
    ];
}

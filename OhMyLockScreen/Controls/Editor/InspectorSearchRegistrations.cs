using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Controls.Components;
using OhMyLockScreen.Controls.Rules;
using OhMyLockScreen.Models.Features.Appearance;
using OhMyLockScreen.Models.Features.Layout;
using OhMyLockScreen.Models.Features.Visibility;
using OhMyLockScreen.Models.Scene;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Controls.Editing;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Controls.Editor;

internal static class InspectorSearchRegistrations
{
    public static void AddInspectorSearch(IServiceCollection services)
    {
        AddLayout(services);
        AddCountdown(services);
        AddWebView(services);

        services.AddPropertySearch<DateSettingsControl, DateComponentSettings>(
            new PropertySearchEntry("FormatHelp", "日期格式说明", "查看年份、月份、日期和星期的格式示例。"));
        services.AddPropertySearch<VideoSettingsControl, VideoComponentSettings>(
            new("VideoFile", "视频文件", "选择要播放的视频。"),
            new("ClearVideo", "清除已选视频", "移除当前选择的视频。", Prerequisite: "VideoFile", Hint: "选择视频后可用"));
        services.AddPropertySearch<HideByRulesSettingsControl, HideByRulesSettings>(
            new PropertySearchEntry(nameof(HideByRulesSettings.Ruleset), "编辑规则集", "设置按规则隐藏组件的条件。"));
        services.AddPropertySearch<ShadowSettingsControl, ShadowFeatureSettings>(
            new("Reset", "重置阴影", "恢复默认的阴影设置。"),
            new("Presets", "阴影预设", "选择柔和、悬浮、清晰或柔光阴影。"));
        services.AddPropertySearch<StrokeSettingsControl, StrokeFeatureSettings>(
            new PropertySearchEntry("Reset", "重置描边", "恢复默认的描边设置。"));
        services.AddPropertySearch<OpacitySettingsControl, OpacityFeatureSettings>(
            new PropertySearchEntry("Reset", "重置不透明度", "恢复默认的不透明度设置。"));
    }

    private static void AddLayout(IServiceCollection services)
    {
        const string kind = nameof(ILayoutSettings.Kind);
        PropertySearchEntry[] layout =
        [
            new(kind, "布局方式", "选择子组件的排列方式。", "画布 堆叠 环绕 网格"),
            new(nameof(ILayoutSettings.Orientation), "方向", "设置子组件的排列方向。", "纵向 横向",
                Prerequisite: kind, Hint: "适用于堆叠和环绕布局"),
            new(nameof(ILayoutSettings.Spacing), "间距", "设置相邻子组件或网格之间的空隙。",
                Prerequisite: kind, Hint: "适用于堆叠、环绕和网格布局"),
            new(nameof(ILayoutSettings.Rows), "网格行", "编辑网格的行数和行高。",
                Prerequisite: kind, Hint: "适用于网格布局"),
            new(nameof(ILayoutSettings.Columns), "网格列", "编辑网格的列数和列宽。",
                Prerequisite: kind, Hint: "适用于网格布局")
        ];
        services.AddPropertySearch<LayoutPanelSettingsControl, LayerSettings>(layout);
        services.AddPropertySearch<ContainerSettingsControl, ContainerComponentSettings>(layout);

        services.AddPropertySearch<LayoutSettingsControl, LayoutFeatureSettings>(
            new(nameof(LayoutFeatureSettings.IsAutoWidth), "自动宽度", "根据内容或布局自动确定宽度。"),
            new(nameof(LayoutFeatureSettings.IsAutoHeight), "自动高度", "根据内容或布局自动确定高度。"),
            new(nameof(LayoutFeatureSettings.HorizontalAlignment), "水平对齐", Keywords: "左对齐 水平居中 右对齐 水平拉伸"),
            new(nameof(LayoutFeatureSettings.VerticalAlignment), "垂直对齐", Keywords: "顶部对齐 垂直居中 底部对齐 垂直拉伸"));
        services.AddPropertySearch<ViewboxSettingsControl, ViewboxComponentSettings>(
            new(nameof(ViewboxComponentSettings.IsAutoBaseWidth), "自动宽度", "按原始内容确定缩放前的基础宽度。"),
            new(nameof(ViewboxComponentSettings.IsAutoBaseHeight), "自动高度", "按原始内容确定缩放前的基础高度。"),
            new(nameof(ViewboxComponentSettings.AlignmentX), "水平对齐", Keywords: "左对齐 水平居中 右对齐"),
            new(nameof(ViewboxComponentSettings.AlignmentY), "竖直对齐", Keywords: "顶部对齐 垂直居中 底部对齐"));

        PropertySearchEntry[] transform =
        [
            new("Reset", "重置变换", "恢复默认的变换设置。"),
            new("Rotate90", "顺时针旋转 90°", "将内容顺时针旋转九十度。"),
            new(nameof(TransformSettingsBase.FlipHorizontal), "水平翻转", "将内容左右镜像。"),
            new(nameof(TransformSettingsBase.FlipVertical), "垂直翻转", "将内容上下镜像。"),
            new(nameof(TransformSettingsBase.IsScaleLocked), "等比锁定", "调整缩放时保持宽高比例。", "等比缩放"),
            new("OriginPresets", "变换中心预设", "在九个位置中选择变换中心。",
                "左上角 顶部居中 右上角 左侧居中 右侧居中 左下角 底部居中 右下角")
        ];
        services.AddPropertySearch<TransformSettingsControl, TransformFeatureSettings>(transform);
        services.AddPropertySearch<TransformSettingsControl, Transform3DFeatureSettings>(transform);
    }

    private static void AddCountdown(IServiceCollection services)
    {
        const string source = nameof(CountdownComponentSettings.Source);
        const string fixedHint = "适用于固定时间倒计时";
        const string cycleHint = "适用于周期倒计时";
        const string eventStyle = nameof(CountdownComponentSettings.CustomizeEventNameText);
        const string countdownStyle = nameof(CountdownComponentSettings.CustomizeCountdownText);
        const string connectorStyle = nameof(CountdownComponentSettings.CustomizeConnectorsText);
        const string compact = nameof(CountdownComponentSettings.Compact);
        services.AddPropertySearch<CountdownSettingsControl, CountdownComponentSettings>(
            new(nameof(CountdownComponentSettings.StartTime), "开始时间", "设置开始日期和开始时刻。",
                Prerequisite: source, Hint: fixedHint),
            new(nameof(CountdownComponentSettings.EndTime), "结束时间", "设置结束日期和结束时刻。",
                Prerequisite: source, Hint: fixedHint),
            new(nameof(CountdownComponentSettings.CycleStartTime), "周期起点", "设置周期开始日期和周期开始时刻。",
                Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.CycleDuration), "计时时长", Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.AdvancedCycleTiming), "高级计时", Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.CycleBeforeDuration), "周期前时长", Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.CycleAfterDuration), "周期后时长", Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.LimitCycles), "限制周期次数", Prerequisite: source, Hint: cycleHint),
            new(nameof(CountdownComponentSettings.CycleCount), "周期次数", Prerequisite: source, Hint: cycleHint),
            new("FormatHelp", "格式变量说明", "查看倒计时显示格式中的时间和进度变量。"),
            new(eventStyle, "自定义事件名文本样式", "为事件名单独设置字号和加粗。"),
            new(nameof(CountdownComponentSettings.EventNameFontSize), "事件名字号", "设置事件名称的字体大小。", TargetKey: eventStyle),
            new(nameof(CountdownComponentSettings.IsEventNameBold), "事件名加粗", "用粗体显示事件名称。", TargetKey: eventStyle),
            new(nameof(CountdownComponentSettings.EmphasizeEventName), "事件名使用强调色", "使用强调画刷显示事件名称。", TargetKey: eventStyle),
            new(countdownStyle, "自定义倒计时文本样式", "为倒计时文本单独设置字号和加粗。"),
            new(nameof(CountdownComponentSettings.CountdownFontSize), "倒计时字号", "设置倒计时文本的字体大小。", TargetKey: countdownStyle),
            new(nameof(CountdownComponentSettings.IsCountdownBold), "倒计时加粗", "用粗体显示倒计时文本。", TargetKey: countdownStyle),
            new(nameof(CountdownComponentSettings.EmphasizeCountdown), "倒计时使用强调色", "使用强调画刷显示倒计时文本。", TargetKey: countdownStyle),
            new(connectorStyle, "自定义连接词文本样式", "为连接词单独设置字号和加粗。",
                Prerequisite: compact, Hint: "关闭紧凑模式后可用"),
            new(nameof(CountdownComponentSettings.ConnectorsFontSize), "连接词字号", "设置连接词的字体大小。",
                Prerequisite: compact, Hint: "关闭紧凑模式后可用", TargetKey: connectorStyle),
            new(nameof(CountdownComponentSettings.IsConnectorsBold), "连接词加粗", "用粗体显示连接词。",
                Prerequisite: compact, Hint: "关闭紧凑模式后可用", TargetKey: connectorStyle),
            new(nameof(CountdownComponentSettings.EmphasizeConnectors), "连接词使用强调色", "使用强调画刷显示连接词。",
                Prerequisite: compact, Hint: "关闭紧凑模式后可用", TargetKey: connectorStyle));
    }

    private static void AddWebView(IServiceCollection services)
    {
        const string source = nameof(WebView2ComponentSettings.SourceMode);
        const string wallpaper = "WallpaperOptions";
        const string wallpaperHint = "适用于 Wallpaper Engine 网页壁纸";
        services.AddPropertySearch<WebView2SettingsControl, WebView2ComponentSettings>(
            new(source, "网页来源类型", "选择网站或本地网页。"),
            new(nameof(WebView2ComponentSettings.Uri), "网页地址", Keywords: "网址 URL",
                Prerequisite: source, Hint: "适用于网站"),
            new("Package", "网页资源包（ZIP）", "选择本地网页压缩包。", Prerequisite: source, Hint: "适用于本地网页"),
            new(nameof(WebView2ComponentSettings.EntryFile), "入口文件", "在网页资源包中选择 HTML 文件。",
                Prerequisite: "Package", Hint: "选择本地网页资源包后可用"),
            new(wallpaper, "Wallpaper Engine 壁纸选项", "配置网页壁纸运行环境和自定义选项。",
                Prerequisite: "Package", Hint: wallpaperHint),
            new(nameof(WebView2ComponentSettings.WallpaperEngineLifecycleMode), "报告运行模式",
                Prerequisite: wallpaper, Hint: wallpaperHint),
            new(nameof(WebView2ComponentSettings.WallpaperEngineFpsLimit), "FPS 限制", Keywords: "帧率",
                Prerequisite: wallpaper, Hint: wallpaperHint),
            new(nameof(WebView2ComponentSettings.WallpaperEngineLanguage), "壁纸语言",
                Prerequisite: wallpaper, Hint: wallpaperHint),
            new("CustomWallpaperProperties", "壁纸自定义选项", "调整网页壁纸提供的自定义属性。",
                Prerequisite: wallpaper, Hint: "需要支持自定义选项的网页壁纸"),
            new("ResetWallpaperProperties", "重置壁纸自定义选项", "恢复网页壁纸的默认选项。",
                Prerequisite: wallpaper, Hint: "需要支持自定义选项的网页壁纸"));
    }
}

// Adapted from ClassIsland's CountDownComponentSettings, GPL-3.0.
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
using OhMyLockScreen.Shared.Attributes.Editing;
using OhMyLockScreen.Shared.Models;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Core.Attributes.Serialization;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Data;

namespace OhMyLockScreen.Models.Scene;

public enum CountdownSource
{
    Fixed,
    Cycle,
    Today,
    Week
}

public enum CountdownProgressMode
{
    Bar,
    Ring,
    None
}

[AutoJsonTypeName("omls.countdown")]
[Bindable]
public partial class CountdownComponentSettings : ManagedObject, IComponentSettings
{
    [ManagedProperty(DefaultValue = "倒计时")]
    [EditorProperty("事件名称", Description = "设置倒计时显示的事件名称。")]
    public partial string EventName { get; set; }

    [ManagedProperty]
    [EditorProperty("倒计时来源", Description = "选择固定时间、周期、今天或本周。", OptionsProvider = typeof(CountdownSourceOptions))]
    public partial CountdownSource Source { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultDate))]
    [SchemaAnnotation("本地开始日期和时间。")]
    public partial DateTime StartTime { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultEndTime))]
    [SchemaAnnotation("本地结束日期和时间。")]
    public partial DateTime EndTime { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultDate))]
    public partial DateTime CycleStartTime { get; set; }

    [ManagedProperty(DefaultValueFactory = nameof(CreateDefaultCycleDuration))]
    [EditorProperty("计时时长", Description = "每轮实际计时的时长，必须大于零。")]
    public partial TimeSpan CycleDuration { get; set; }

    [ManagedProperty]
    [EditorProperty("高级计时", Description = "分别设置每轮计时前后的等待时长。")]
    public partial bool AdvancedCycleTiming { get; set; }

    [ManagedProperty]
    [EditorProperty("周期前时长", Description = "每轮计时开始前等待的时长。")]
    [EditorVisibleWhen(nameof(AdvancedCycleTiming), true)]
    public partial TimeSpan CycleBeforeDuration { get; set; }

    [ManagedProperty]
    [EditorProperty("周期后时长", Description = "每轮计时结束后等待的时长。")]
    [EditorVisibleWhen(nameof(AdvancedCycleTiming), true)]
    public partial TimeSpan CycleAfterDuration { get; set; }

    [ManagedProperty]
    [EditorProperty("限制周期次数", Description = "达到指定次数后停止循环。")]
    public partial bool LimitCycles { get; set; }

    [ManagedProperty(DefaultValue = 2)]
    [SchemaAnnotation("计时周期总数，包含第一轮。", Minimum = 1)]
    [EditorProperty("周期次数", Description = "计入第一轮在内的总次数。")]
    [NumberEditor(Maximum = 33550336, SliderMaximum = 100)]
    [EditorVisibleWhen(nameof(LimitCycles), true)]
    public partial int CycleCount { get; set; }

    [ManagedProperty(DefaultValue = DayOfWeek.Monday)]
    [EditorProperty("每周的第一天", Description = "根据所选起始日计算本周的剩余时间。", OptionsProvider = typeof(DayOfWeekOptions))]
    [EditorVisibleWhen(nameof(Source), CountdownSource.Week)]
    public partial DayOfWeek WeekStart { get; set; }

    [ManagedProperty(DefaultValue = "还剩")]
    [EditorProperty("连接词", Description = "设置事件名与倒计时之间的文字。")]
    [EditorVisibleWhen(nameof(Compact), false)]
    public partial string Connector { get; set; }

    [ManagedProperty(DefaultValue = "%D天")]
    [SchemaAnnotation("总量 %D %H %M %S %X，分量 %d %h %m %s %x，已过百分比 %P %p，剩余百分比 %L。")]
    [EditorProperty("倒计时格式", Description = "使用格式变量指定要显示的时间和进度。")]
    public partial string Format { get; set; }

    [ManagedProperty]
    [EditorProperty("紧凑模式", Description = "隐藏事件与倒计时之间的连接词。")]
    public partial bool Compact { get; set; }

    [ManagedProperty(Notify = new[] { nameof(EffectiveCountdownFontSize) })]
    [EditorProperty("多行显示", Description = "将事件名和倒计时分行显示。")]
    public partial bool Multiline { get; set; }

    [ManagedProperty]
    [EditorProperty("进度显示", Description = "选择进度条、进度环或隐藏进度。", OptionsProvider = typeof(CountdownProgressModeOptions))]
    public partial CountdownProgressMode ProgressMode { get; set; }

    [ManagedProperty]
    [EditorProperty("反转进度", Description = "切换已过进度与剩余进度。")]
    [EditorVisibleWhen(nameof(ProgressMode), CountdownProgressMode.None, NotEqual = true)]
    public partial bool InvertProgress { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("自定义事件名文本样式（字号与加粗），关闭时继承上级文本样式。")]
    public partial bool CustomizeEventNameText { get; set; }

    [ManagedProperty(DefaultValue = 16d)]
    [SchemaAnnotation("事件名字号。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    public partial double EventNameFontSize { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("事件名加粗。")]
    public partial bool IsEventNameBold { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("事件名使用强调色。")]
    public partial bool EmphasizeEventName { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("自定义倒计时文本样式（字号与加粗），关闭时继承上级文本样式。")]
    public partial bool CustomizeCountdownText { get; set; }

    [ManagedProperty(Notify = new[] { nameof(EffectiveCountdownFontSize) })]
    [SchemaAnnotation("倒计时字号，留空时单行 16、多行 32。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    public partial double? CountdownFontSize { get; set; }

    [JsonIgnore]
    public double EffectiveCountdownFontSize
    {
        get => ResolveFontSize(CountdownFontSize, Multiline);
        set => BaseValues.EffectiveCountdownFontSize = value;
    }

    public partial class BaseValueView
    {
        public double EffectiveCountdownFontSize
        {
            get => ResolveFontSize(CountdownFontSize, Multiline);
            set
            {
                if (value is >= 1 and <= 512 && value != EffectiveCountdownFontSize)
                {
                    CountdownFontSize = value;
                }
            }
        }
    }

    [ManagedProperty(DefaultValue = true)]
    [SchemaAnnotation("倒计时文本加粗。")]
    public partial bool IsCountdownBold { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("倒计时文本使用强调色。")]
    public partial bool EmphasizeCountdown { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("自定义连接词文本样式（字号与加粗），关闭时继承上级文本样式。")]
    public partial bool CustomizeConnectorsText { get; set; }

    [ManagedProperty(DefaultValue = 16d)]
    [SchemaAnnotation("连接词字号。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    public partial double ConnectorsFontSize { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("连接词加粗。")]
    public partial bool IsConnectorsBold { get; set; }

    [ManagedProperty]
    [SchemaAnnotation("连接词使用强调色。")]
    public partial bool EmphasizeConnectors { get; set; }

    [ManagedProperty]
    [EditorProperty("强调画刷", Description = "为启用强调色的文字和进度设置画刷。")]
    public partial Brush? AccentBrush { get; set; }

    [ManagedProperty(DefaultValue = true)]
    [EditorProperty("进度使用强调色", Description = "将强调画刷用于进度条或进度环。")]
    [EditorVisibleWhen(nameof(ProgressMode), CountdownProgressMode.None, NotEqual = true)]
    public partial bool EmphasizeProgress { get; set; }

    private static double ResolveFontSize(double? size, bool multiline) =>
        size is >= 1 and <= 512 ? size.Value : multiline ? 32 : 16;

    private static DateTime CreateDefaultDate() => DateTimeOffset.Now.Date;

    private static DateTime CreateDefaultEndTime() => DateTimeOffset.Now.Date.AddDays(14);

    private static TimeSpan CreateDefaultCycleDuration() => TimeSpan.FromDays(1);
}

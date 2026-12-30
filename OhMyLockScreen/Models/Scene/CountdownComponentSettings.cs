// Adapted from ClassIsland's CountDownComponentSettings, GPL-3.0.
using System.Text.Json.Serialization;
using OhMyLockScreen.Core.Properties;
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
    public partial string EventName { get; set; }

    [ManagedProperty]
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
    public partial TimeSpan CycleDuration { get; set; }

    [ManagedProperty]
    public partial bool AdvancedCycleTiming { get; set; }

    [ManagedProperty]
    public partial TimeSpan CycleBeforeDuration { get; set; }

    [ManagedProperty]
    public partial TimeSpan CycleAfterDuration { get; set; }

    [ManagedProperty]
    public partial bool LimitCycles { get; set; }

    [ManagedProperty(DefaultValue = 2)]
    [SchemaAnnotation("计时周期总数，包含第一轮。", Minimum = 1)]
    public partial int CycleCount { get; set; }

    [ManagedProperty(DefaultValue = DayOfWeek.Monday)]
    public partial DayOfWeek WeekStart { get; set; }

    [ManagedProperty(DefaultValue = "还剩")]
    public partial string Connector { get; set; }

    [ManagedProperty(DefaultValue = "%D天")]
    [SchemaAnnotation("总量 %D %H %M %S %X，分量 %d %h %m %s %x，已过百分比 %P %p，剩余百分比 %L。")]
    public partial string Format { get; set; }

    [ManagedProperty]
    public partial bool Compact { get; set; }

    [ManagedProperty(Notify = new[] { nameof(EffectiveCountdownFontSize) })]
    public partial bool Multiline { get; set; }

    [ManagedProperty]
    public partial CountdownProgressMode ProgressMode { get; set; }

    [ManagedProperty]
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
    public partial Brush? AccentBrush { get; set; }

    [ManagedProperty(DefaultValue = true)]
    public partial bool EmphasizeProgress { get; set; }

    private static double ResolveFontSize(double? size, bool multiline) =>
        size is >= 1 and <= 512 ? size.Value : multiline ? 32 : 16;

    private static DateTime CreateDefaultDate() => DateTimeOffset.Now.Date;

    private static DateTime CreateDefaultEndTime() => DateTimeOffset.Now.Date.AddDays(14);

    private static TimeSpan CreateDefaultCycleDuration() => TimeSpan.FromDays(1);
}

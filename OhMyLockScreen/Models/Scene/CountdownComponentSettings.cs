// Adapted from ClassIsland's CountDownComponentSettings, GPL-3.0.
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Shared.Abstractions.Models.Scene;
using OhMyLockScreen.Shared.Attributes.Schema;
using OhMyLockScreen.Shared.Attributes.Serialization;
using Windows.UI.Xaml.Media;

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
public partial class CountdownComponentSettings : ObservableObject, IComponentSettings
{
    [ObservableProperty]
    private string _eventName = "倒计时";

    [ObservableProperty]
    private CountdownSource _source;

    [ObservableProperty]
    [property: SchemaAnnotation("本地开始日期和时间。")]
    private DateTime _startTime = DateTimeOffset.Now.Date;

    [ObservableProperty]
    [property: SchemaAnnotation("本地结束日期和时间。")]
    private DateTime _endTime = DateTimeOffset.Now.Date.AddDays(14);

    [ObservableProperty]
    private DateTime _cycleStartTime = DateTimeOffset.Now.Date;

    [ObservableProperty]
    private TimeSpan _cycleDuration = TimeSpan.FromDays(1);

    [ObservableProperty]
    private bool _advancedCycleTiming;

    [ObservableProperty]
    private TimeSpan _cycleBeforeDuration;

    [ObservableProperty]
    private TimeSpan _cycleAfterDuration;

    [ObservableProperty]
    private bool _limitCycles;

    [ObservableProperty]
    [property: SchemaAnnotation("计时周期总数，包含第一轮。", Minimum = 1)]
    private int _cycleCount = 2;

    [ObservableProperty]
    private DayOfWeek _weekStart = DayOfWeek.Monday;

    [ObservableProperty]
    private string _connector = "还剩";

    [ObservableProperty]
    [property: SchemaAnnotation("总量 %D %H %M %S %X，分量 %d %h %m %s %x，已过百分比 %P %p，剩余百分比 %L。")]
    private string _format = "%D天";

    [ObservableProperty]
    private bool _compact;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveCountdownFontSize))]
    private bool _multiline;

    [ObservableProperty]
    private CountdownProgressMode _progressMode;

    [ObservableProperty]
    private bool _invertProgress;

    [ObservableProperty]
    [property: SchemaAnnotation("自定义事件名文本样式（字号与加粗），关闭时继承上级文本样式。")]
    private bool _customizeEventNameText = true;

    [ObservableProperty]
    [property: SchemaAnnotation("事件名字号。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    private double _eventNameFontSize = 16;

    [ObservableProperty]
    [property: SchemaAnnotation("事件名加粗。")]
    private bool _isEventNameBold = true;

    [ObservableProperty]
    [property: SchemaAnnotation("事件名使用强调色。")]
    private bool _emphasizeEventName;

    [ObservableProperty]
    [property: SchemaAnnotation("自定义倒计时文本样式（字号与加粗），关闭时继承上级文本样式。")]
    private bool _customizeCountdownText = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveCountdownFontSize))]
    [property: SchemaAnnotation("倒计时字号，留空时单行 16、多行 32。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    private double? _countdownFontSize;

    [JsonIgnore]
    public double EffectiveCountdownFontSize
    {
        get => CountdownFontSize is >= 1 and <= 512 ? CountdownFontSize.Value : Multiline ? 32 : 16;
        set
        {
            if (value is >= 1 and <= 512 && value != EffectiveCountdownFontSize)
            {
                CountdownFontSize = value;
            }
        }
    }

    [ObservableProperty]
    [property: SchemaAnnotation("倒计时文本加粗。")]
    private bool _isCountdownBold = true;

    [ObservableProperty]
    [property: SchemaAnnotation("倒计时文本使用强调色。")]
    private bool _emphasizeCountdown;

    [ObservableProperty]
    [property: SchemaAnnotation("自定义连接词文本样式（字号与加粗），关闭时继承上级文本样式。")]
    private bool _customizeConnectorsText;

    [ObservableProperty]
    [property: SchemaAnnotation("连接词字号。", Minimum = 1, Maximum = 512, Unit = "DIP")]
    private double _connectorsFontSize = 16;

    [ObservableProperty]
    [property: SchemaAnnotation("连接词加粗。")]
    private bool _isConnectorsBold;

    [ObservableProperty]
    [property: SchemaAnnotation("连接词使用强调色。")]
    private bool _emphasizeConnectors;

    [ObservableProperty]
    private Brush? _accentBrush;

    [ObservableProperty]
    private bool _emphasizeProgress = true;
}

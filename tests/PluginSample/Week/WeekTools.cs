using System.ComponentModel;
using ModelContextProtocol.Server;

namespace Week;

[McpServerToolType]
public sealed class WeekTools(WeekFormatter formatter)
{
    [McpServerTool(Name = "week_format", Title = "格式化周数", ReadOnly = true,
        Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("将周数格式化为示例组件使用的罗马数字文本。")]
    public string Format([Description("周数，范围 1 到 53。")] int week)
    {
        if (week is < 1 or > 53)
        {
            throw new ArgumentOutOfRangeException(nameof(week));
        }

        return formatter.Format(week);
    }
}

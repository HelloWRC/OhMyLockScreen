using PolyType;
using StreamJsonRpc;

namespace Week.Contracts;

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IWeekService
{
    Task<string> GetWeekSummaryAsync(CancellationToken cancellationToken);
}

[JsonRpcContract, GenerateShape(IncludeMethods = MethodShapeFlags.PublicInstance)]
public partial interface IWeekClient
{
    Task<string> FormatWeekAsync(int week, CancellationToken cancellationToken);
}

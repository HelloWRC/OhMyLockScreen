using System.Text.Json.Serialization;

namespace OhMyLockScreen.Shared.Models.Scripting;

internal enum JsDriverErrorKind
{
    Syntax,
    Initialization,
    Runtime,
    Limit
}

internal sealed record JsDriverError(JsDriverErrorKind Kind, string Message, int? Line, int? Column);

public sealed record JsDriverDefinition
{
    public const string DefaultScript = "const value = useValue();\nreturn () => value();";

    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool Enabled { get; init; } = true;

    [JsonPropertyName("script")]
    public string Script { get; init; } = DefaultScript;
}

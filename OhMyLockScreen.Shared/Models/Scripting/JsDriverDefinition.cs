using System.Text.Json.Serialization;

namespace OhMyLockScreen.Shared.Models.Scripting;

public sealed record JsDriverDefinition
{
    public const string DefaultScript = "const value = useValue();\nreturn () => value();";

    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public bool Enabled { get; init; } = true;

    [JsonPropertyName("script")]
    public string Script { get; init; } = DefaultScript;
}

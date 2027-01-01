using System.Text.Json;
using System.Text.Json.Serialization;

namespace OhMyLockScreen.Shared.Helpers.Serialization;

/// <summary>读取标准 GUID 或场景目录使用的紧凑格式，保存时统一带连字符。</summary>
internal sealed class SceneIdJsonConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String
            && (reader.TryGetGuid(out var id) || Guid.TryParseExact(reader.GetString(), "N", out id)))
        {
            return id;
        }

        throw new JsonException("场景标识必须为有效的 GUID。");
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}

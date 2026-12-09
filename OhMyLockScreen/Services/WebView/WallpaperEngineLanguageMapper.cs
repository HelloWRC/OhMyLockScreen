using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OhMyLockScreen.Services.WebView;

public sealed record WallpaperEngineLanguageOption(string? Code, string DisplayName);

/// <summary>Wallpaper Engine 官方语言代码映射与 project.json 属性本地化解析。</summary>
public static partial class WallpaperEngineLanguageMapper
{
    public const string FallbackLanguageCode = "en-us";

    public static IReadOnlyList<WallpaperEngineLanguageOption> SupportedOptions { get; } =
    [
        new(null, "跟随系统"),
        new("zh-chs", "简体中文（zh-chs）"),
        new("zh-cht", "繁體中文（zh-cht）"),
        new("en-us", "English（en-us）"),
        new("ja-jp", "日本語（ja-jp）"),
        new("ko-kr", "한국어（ko-kr）"),
        new("de-de", "Deutsch（de-de）"),
        new("fr-fr", "Français（fr-fr）"),
        new("ru-ru", "Русский（ru-ru）"),
        new("es-es", "Español - España（es-es）"),
        new("es-419", "Español - Latinoamérica（es-419）"),
        new("pt-br", "Português - Brasil（pt-br）"),
        new("pt-pt", "Português - Portugal（pt-pt）"),
        new("it-it", "Italiano（it-it）"),
        new("pl-pl", "Polski（pl-pl）"),
        new("tr-tr", "Türkçe（tr-tr）"),
        new("uk-ua", "Українська（uk-ua）"),
        new("nl-nl", "Nederlands（nl-nl）"),
        new("sv-se", "Svenska（sv-se）"),
        new("da-dk", "Dansk（da-dk）"),
        new("fi-fi", "Suomi（fi-fi）"),
        new("nb-no", "Norsk Bokmål（nb-no）"),
        new("cs-cz", "Čeština（cs-cz）"),
        new("hu-hu", "Magyar（hu-hu）"),
        new("ro-ro", "Română（ro-ro）"),
        new("bg-bg", "Български（bg-bg）"),
        new("el-gr", "Ελληνικά（el-gr）"),
        new("ar-sa", "العربية（ar-sa）"),
        new("he-il", "עברית（he-il）"),
        new("fa-ir", "فارسی（fa-ir）"),
        new("th-th", "ไทย（th-th）"),
        new("vi-vn", "Tiếng Việt（vi-vn）"),
        new("id-id", "Bahasa Indonesia（id-id）"),
        new("ms-my", "Bahasa Melayu（ms-my）"),
        new("fil-ph", "Filipino（fil-ph）"),
        new("sk-sk", "Slovenčina（sk-sk）"),
        new("sl-si", "Slovenščina（sl-si）"),
        new("lt-lt", "Lietuvių（lt-lt）"),
        new("be-by", "Беларуская（be-by）")
    ];

    private static readonly HashSet<string> SupportedCodeSet = new(
        SupportedOptions.Where(o => o.Code != null).Select(o => o.Code!),
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> LanguagePrefixFallback = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ar"] = "ar-sa",
        ["be"] = "be-by",
        ["bg"] = "bg-bg",
        ["cs"] = "cs-cz",
        ["da"] = "da-dk",
        ["de"] = "de-de",
        ["el"] = "el-gr",
        ["en"] = "en-us",
        ["es"] = "es-es",
        ["fa"] = "fa-ir",
        ["fi"] = "fi-fi",
        ["fil"] = "fil-ph",
        ["tl"] = "fil-ph",
        ["fr"] = "fr-fr",
        ["he"] = "he-il",
        ["iw"] = "he-il",
        ["hu"] = "hu-hu",
        ["id"] = "id-id",
        ["in"] = "id-id",
        ["it"] = "it-it",
        ["ja"] = "ja-jp",
        ["ko"] = "ko-kr",
        ["lt"] = "lt-lt",
        ["ms"] = "ms-my",
        ["nb"] = "nb-no",
        ["no"] = "nb-no",
        ["nl"] = "nl-nl",
        ["pl"] = "pl-pl",
        ["pt"] = "pt-br",
        ["ro"] = "ro-ro",
        ["ru"] = "ru-ru",
        ["sk"] = "sk-sk",
        ["sl"] = "sl-si",
        ["sv"] = "sv-se",
        ["th"] = "th-th",
        ["tr"] = "tr-tr",
        ["uk"] = "uk-ua",
        ["vi"] = "vi-vn"
    };

    private static readonly Dictionary<string, (string ZhChs, string ZhCht, string EnUs)> BuiltinUiTokens =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["ui_browse_properties_scheme_color"] = ("主题颜色", "主題色彩", "Scheme color"),
            ["ui_browse_properties_color"] = ("颜色", "色彩", "Color"),
            ["ui_browse_properties_speed"] = ("速度", "速度", "Speed"),
            ["ui_browse_properties_opacity"] = ("不透明度", "不透明度", "Opacity"),
            ["ui_browse_properties_alignment"] = ("对齐方式", "對齊方式", "Alignment"),
            ["ui_browse_properties_volume"] = ("音量", "音量", "Volume"),
            ["ui_browse_properties_playback_rate"] = ("播放速率", "播放速率", "Playback rate"),
            ["ui_browse_properties_audio_recording"] = ("音频录制", "音訊錄製", "Audio recording")
        };

    public static string? NormalizeConfiguredLanguage(string? configuredLanguage)
    {
        if (string.IsNullOrWhiteSpace(configuredLanguage))
        {
            return null;
        }

        var trimmed = configuredLanguage.Trim().Replace('_', '-').ToLowerInvariant();
        return SupportedCodeSet.Contains(trimmed) ? trimmed : null;
    }

    public static string ResolveLanguageCode(string? configuredLanguage, CultureInfo? systemCulture = null)
    {
        if (NormalizeConfiguredLanguage(configuredLanguage) is { } explicitCode)
        {
            return explicitCode;
        }

        var culture = systemCulture ?? CultureInfo.CurrentUICulture;
        return MapCultureToWallpaperLanguage(culture);
    }

    public static string MapCultureToWallpaperLanguage(CultureInfo? culture)
    {
        if (culture == null || string.IsNullOrWhiteSpace(culture.Name))
        {
            return FallbackLanguageCode;
        }

        var name = culture.Name.Replace('_', '-').ToLowerInvariant();
        if (SupportedCodeSet.Contains(name))
        {
            return name;
        }

        if (name.StartsWith("zh", StringComparison.Ordinal))
        {
            if (name.Contains("hant", StringComparison.Ordinal)
                || name.EndsWith("-tw", StringComparison.Ordinal)
                || name.EndsWith("-hk", StringComparison.Ordinal)
                || name.EndsWith("-mo", StringComparison.Ordinal))
            {
                return "zh-cht";
            }

            return "zh-chs";
        }

        if (name.StartsWith("es-", StringComparison.Ordinal) && name != "es-es")
        {
            return "es-419";
        }

        if (name == "pt-pt")
        {
            return "pt-pt";
        }

        var primary = culture.TwoLetterISOLanguageName.ToLowerInvariant();
        if (LanguagePrefixFallback.TryGetValue(primary, out var mapped))
        {
            return mapped;
        }

        var dash = name.IndexOf('-');
        if (dash > 0 && LanguagePrefixFallback.TryGetValue(name[..dash], out var prefixMapped))
        {
            return prefixMapped;
        }

        return FallbackLanguageCode;
    }

    public static string ResolveLocalizedText(
        WallpaperEngineProjectInfo project,
        string languageCode,
        string? rawText,
        string? fallbackKey = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return fallbackKey ?? string.Empty;
        }

        var trimmed = rawText.Trim();
        var resolved = TryLookupToken(project, languageCode, trimmed) ?? trimmed;
        return StripSimpleMarkdown(resolved);
    }

    private static string? TryLookupToken(
        WallpaperEngineProjectInfo project,
        string languageCode,
        string token)
    {
        var table = project.LocalizationTable;
        if (table.Count > 0)
        {
            if (table.TryGetValue(languageCode, out var langDict)
                && langDict.TryGetValue(token, out var exactValue)
                && !string.IsNullOrEmpty(exactValue))
            {
                return exactValue;
            }

            // 兼容部分项目使用 zh-cn / zh-tw 作为键名。
            var alternateCode = languageCode switch
            {
                "zh-chs" => "zh-cn",
                "zh-cht" => "zh-tw",
                _ => null
            };
            if (alternateCode != null
                && table.TryGetValue(alternateCode, out var altDict)
                && altDict.TryGetValue(token, out var altValue)
                && !string.IsNullOrEmpty(altValue))
            {
                return altValue;
            }

            if (table.TryGetValue(FallbackLanguageCode, out var fallbackDict)
                && fallbackDict.TryGetValue(token, out var fallbackValue)
                && !string.IsNullOrEmpty(fallbackValue))
            {
                return fallbackValue;
            }

            foreach (var entry in table.Values)
            {
                if (entry.TryGetValue(token, out var anyValue) && !string.IsNullOrEmpty(anyValue))
                {
                    return anyValue;
                }
            }
        }

        if (BuiltinUiTokens.TryGetValue(token, out var builtin))
        {
            return languageCode.ToLowerInvariant() switch
            {
                "zh-chs" => builtin.ZhChs,
                "zh-cht" => builtin.ZhCht,
                _ => builtin.EnUs
            };
        }

        return null;
    }

    /// <summary>移除 Wallpaper Engine 属性文本中常见的简单 Markdown 语法以便在纯文本控件中清晰展示。</summary>
    internal static string StripSimpleMarkdown(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        // 先处理 [label](url) 链接，仅保留 label。
        var withoutLinks = MarkdownLinkRegex().Replace(text, "$1");
        var sb = new StringBuilder(withoutLinks.Length);
        for (var i = 0; i < withoutLinks.Length; i++)
        {
            var ch = withoutLinks[i];
            if (ch == '\\' && i + 1 < withoutLinks.Length)
            {
                var next = withoutLinks[i + 1];
                if (next is '*' or '~' or '[' or ']' or '(' or ')' or '\\')
                {
                    sb.Append(next);
                    i++;
                    continue;
                }
            }

            if (ch == '*')
            {
                if (i + 1 < withoutLinks.Length && withoutLinks[i + 1] == '*')
                {
                    i++;
                }

                continue;
            }

            if (ch == '~' && i + 1 < withoutLinks.Length && withoutLinks[i + 1] == '~')
            {
                i++;
                continue;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"\[([^\]]+)\]\((?:https?://|www\.|mailto:|steam://)[^)]+\)", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownLinkRegex();
}

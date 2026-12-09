using System.Text.Json.Serialization;
using OhMyLockScreen.Shared.Models.Media;

namespace OhMyLockScreen.Services.WebView;

public sealed record WallpaperEngineMediaStatusPayload(
    [property: JsonPropertyName("enabled")] bool Enabled);

public sealed record WallpaperEngineMediaPropertiesPayload(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("subTitle")] string SubTitle,
    [property: JsonPropertyName("albumTitle")] string AlbumTitle,
    [property: JsonPropertyName("albumArtist")] string AlbumArtist,
    [property: JsonPropertyName("genres")] string Genres,
    [property: JsonPropertyName("contentType")] string ContentType);

public sealed record WallpaperEngineMediaThumbnailPayload(
    [property: JsonPropertyName("thumbnail")] string Thumbnail,
    [property: JsonPropertyName("primaryColor")] string PrimaryColor,
    [property: JsonPropertyName("secondaryColor")] string SecondaryColor,
    [property: JsonPropertyName("tertiaryColor")] string TertiaryColor,
    [property: JsonPropertyName("textColor")] string TextColor,
    [property: JsonPropertyName("highContrastColor")] string HighContrastColor);

public sealed record WallpaperEngineMediaPlaybackPayload(
    [property: JsonPropertyName("state")] int State);

public sealed record WallpaperEngineMediaTimelinePayload(
    [property: JsonPropertyName("position")] int Position,
    [property: JsonPropertyName("duration")] int Duration);

public sealed record WallpaperEngineMediaDiff(
    WallpaperEngineMediaPropertiesPayload? Properties,
    WallpaperEngineMediaThumbnailPayload? Thumbnail,
    WallpaperEngineMediaPlaybackPayload? Playback,
    WallpaperEngineMediaTimelinePayload? Timeline);

/// <summary>复用 IMediaStateService 的 MediaState 快照构建 Wallpaper Engine 媒体集成事件与差分。</summary>
public sealed class WallpaperEngineMediaAdapter
{
    public const int PlaybackStopped = 0;
    public const int PlaybackPlaying = 1;
    public const int PlaybackPaused = 2;
    public const string EmptyThumbnailDataUrl = "data:image/png;base64,";
    public const string BlackHex = "#000000";

    private WallpaperEngineMediaPropertiesPayload? _lastProperties;
    private WallpaperEngineMediaThumbnailPayload? _lastThumbnail;
    private ReadOnlyMemory<byte> _lastCoverBytes;
    private uint _lastCoverThemeColor;
    private bool _lastCoverHasSession;
    private WallpaperEngineMediaPlaybackPayload? _lastPlayback;
    private WallpaperEngineMediaTimelinePayload? _lastTimeline;

    public void Reset()
    {
        _lastProperties = null;
        _lastThumbnail = null;
        _lastCoverBytes = ReadOnlyMemory<byte>.Empty;
        _lastCoverThemeColor = 0;
        _lastCoverHasSession = false;
        _lastPlayback = null;
        _lastTimeline = null;
    }

    public WallpaperEngineMediaDiff ComputeDiff(MediaState state, DateTimeOffset now, bool forceAll = false)
    {
        ArgumentNullException.ThrowIfNull(state);

        var nextProps = BuildPropertiesPayload(state);
        WallpaperEngineMediaPropertiesPayload? propsDiff = null;
        if (forceAll || !Equals(_lastProperties, nextProps))
        {
            _lastProperties = nextProps;
            propsDiff = nextProps;
        }

        WallpaperEngineMediaThumbnailPayload? thumbDiff = null;
        var coverChanged = forceAll
            || _lastThumbnail == null
            || _lastCoverHasSession != state.HasSession
            || _lastCoverThemeColor != state.ThemeColor
            || !CoverSequenceEqual(_lastCoverBytes, state.Cover);
        if (coverChanged)
        {
            var nextThumb = BuildThumbnailPayload(state);
            _lastCoverHasSession = state.HasSession;
            _lastCoverThemeColor = state.ThemeColor;
            _lastCoverBytes = state.Cover;
            if (forceAll || !Equals(_lastThumbnail, nextThumb))
            {
                _lastThumbnail = nextThumb;
                thumbDiff = nextThumb;
            }
        }

        var nextPlayback = BuildPlaybackPayload(state);
        WallpaperEngineMediaPlaybackPayload? playbackDiff = null;
        if (forceAll || !Equals(_lastPlayback, nextPlayback))
        {
            _lastPlayback = nextPlayback;
            playbackDiff = nextPlayback;
        }

        var nextTimeline = BuildTimelinePayload(state, now);
        WallpaperEngineMediaTimelinePayload? timelineDiff = null;
        if (forceAll || !Equals(_lastTimeline, nextTimeline))
        {
            _lastTimeline = nextTimeline;
            timelineDiff = nextTimeline;
        }

        return new WallpaperEngineMediaDiff(propsDiff, thumbDiff, playbackDiff, timelineDiff);
    }

    public static WallpaperEngineMediaPropertiesPayload BuildPropertiesPayload(MediaState state)
    {
        if (!state.HasSession)
        {
            return new WallpaperEngineMediaPropertiesPayload(
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty,
                string.Empty);
        }

        var genres = string.IsNullOrEmpty(state.Genres)
            ? string.Empty
            : state.Genres.Replace("、", ", ", StringComparison.Ordinal);

        var contentType = state.PlaybackType?.Trim().ToLowerInvariant() switch
        {
            "music" => "music",
            "video" => "video",
            "image" => "image",
            _ => string.Empty
        };

        return new WallpaperEngineMediaPropertiesPayload(
            state.Title ?? string.Empty,
            state.Artist ?? string.Empty,
            state.Subtitle ?? string.Empty,
            state.AlbumTitle ?? string.Empty,
            state.AlbumArtist ?? string.Empty,
            genres,
            contentType);
    }

    public static WallpaperEngineMediaPlaybackPayload BuildPlaybackPayload(MediaState state)
    {
        if (!state.HasSession)
        {
            return new WallpaperEngineMediaPlaybackPayload(PlaybackStopped);
        }

        var mapped = state.PlaybackStatus switch
        {
            MediaPlaybackStatus.Playing => PlaybackPlaying,
            MediaPlaybackStatus.Paused => PlaybackPaused,
            _ => PlaybackStopped
        };
        return new WallpaperEngineMediaPlaybackPayload(mapped);
    }

    public static WallpaperEngineMediaTimelinePayload BuildTimelinePayload(MediaState state, DateTimeOffset now)
    {
        if (!state.HasSession)
        {
            return new WallpaperEngineMediaTimelinePayload(0, 0);
        }

        var durationSeconds = state.Duration > TimeSpan.Zero
            ? (int)Math.Floor(state.Duration.TotalSeconds)
            : 0;
        var elapsed = state.GetPosition(now) - state.StartTime;
        var positionSeconds = elapsed > TimeSpan.Zero
            ? (int)Math.Floor(elapsed.TotalSeconds)
            : 0;
        if (durationSeconds > 0 && positionSeconds > durationSeconds)
        {
            positionSeconds = durationSeconds;
        }

        return new WallpaperEngineMediaTimelinePayload(positionSeconds, durationSeconds);
    }

    public static WallpaperEngineMediaThumbnailPayload BuildThumbnailPayload(MediaState state)
    {
        if (!state.HasSession || state.Cover.IsEmpty)
        {
            return new WallpaperEngineMediaThumbnailPayload(
                EmptyThumbnailDataUrl,
                BlackHex,
                BlackHex,
                BlackHex,
                BlackHex,
                BlackHex);
        }

        var span = state.Cover.Span;
        var mime = DetectImageMimeType(span);
        var dataUrl = $"data:{mime};base64,{Convert.ToBase64String(span)}";

        var argb = state.ThemeColor;
        var r = (byte)(argb >> 16);
        var g = (byte)(argb >> 8);
        var b = (byte)argb;

        var primaryHex = FormatHex(r, g, b);
        var primaryLum = RelativeLuminance(r, g, b);
        var highContrastIsWhite = ContrastRatio(primaryLum, 1.0) >= ContrastRatio(primaryLum, 0.0);
        var highContrastHex = highContrastIsWhite ? "#FFFFFF" : "#000000";

        var (sr, sg, sb) = ShiftTonal(r, g, b, highContrastIsWhite ? 0.35 : -0.35);
        var (tr, tg, tb) = ShiftTonal(r, g, b, highContrastIsWhite ? 0.65 : -0.65);
        var secondaryHex = FormatHex(sr, sg, sb);
        var tertiaryHex = FormatHex(tr, tg, tb);

        var textHex = ContrastRatio(primaryLum, RelativeLuminance(sr, sg, sb)) >= 4.5
            ? secondaryHex
            : ContrastRatio(primaryLum, RelativeLuminance(tr, tg, tb)) >= 4.5
                ? tertiaryHex
                : highContrastHex;

        return new WallpaperEngineMediaThumbnailPayload(
            dataUrl,
            primaryHex,
            secondaryHex,
            tertiaryHex,
            textHex,
            highContrastHex);
    }

    public static string DetectImageMimeType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8
            && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 6
            && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F'
            && bytes[3] == (byte)'8' && (bytes[4] == (byte)'7' || bytes[4] == (byte)'9')
            && bytes[5] == (byte)'a')
        {
            return "image/gif";
        }

        if (bytes.Length >= 12
            && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return "image/webp";
        }

        if (bytes.Length >= 2 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            return "image/bmp";
        }

        return "image/png";
    }

    private static bool CoverSequenceEqual(ReadOnlyMemory<byte> a, ReadOnlyMemory<byte> b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        if (a.IsEmpty)
        {
            return true;
        }

        if (a.Span == b.Span)
        {
            return true;
        }

        return a.Span.SequenceEqual(b.Span);
    }

    private static (byte R, byte G, byte B) ShiftTonal(byte r, byte g, byte b, double factor)
    {
        if (factor >= 0)
        {
            return (
                (byte)Math.Clamp(Math.Round(r + (255 - r) * factor), 0, 255),
                (byte)Math.Clamp(Math.Round(g + (255 - g) * factor), 0, 255),
                (byte)Math.Clamp(Math.Round(b + (255 - b) * factor), 0, 255));
        }

        var keep = 1.0 + factor;
        return (
            (byte)Math.Clamp(Math.Round(r * keep), 0, 255),
            (byte)Math.Clamp(Math.Round(g * keep), 0, 255),
            (byte)Math.Clamp(Math.Round(b * keep), 0, 255));
    }

    private static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linearize(byte c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(r) + 0.7152 * Linearize(g) + 0.0722 * Linearize(b);
    }

    private static double ContrastRatio(double l1, double l2)
    {
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static string FormatHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";
}

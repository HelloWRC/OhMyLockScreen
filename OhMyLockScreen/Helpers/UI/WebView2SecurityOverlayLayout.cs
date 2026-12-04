namespace OhMyLockScreen.Helpers.UI;

internal readonly record struct SecurityRect(double X, double Y, double Width, double Height)
{
    public double Left => X;
    public double Top => Y;
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public bool IsEmpty => !double.IsFinite(Width) || !double.IsFinite(Height) || Width <= 0 || Height <= 0;
}

internal readonly record struct WebView2SecurityOverlayLayoutResult(
    bool IsVisible,
    SecurityRect AddressBarBounds,
    SecurityRect InputBannerBounds,
    SecurityRect WarningScrimBounds,
    SecurityRect WarningCardBounds);

/// <summary>计算 WebView2 安全覆盖层各区域位置，保证地址栏、输入横幅和警告窗口始终处于屏幕可见范围内。</summary>
internal static class WebView2SecurityOverlayLayout
{
    internal const double DefaultAddressBarHeight = 36;
    internal const double DefaultInputBannerHeight = 50;
    internal const double DefaultWarningCardHeight = 230;
    internal const double MinAddressBarWidth = 320;
    internal const double MinInputBannerWidth = 420;
    internal const double MinWarningCardWidth = 360;

    public static WebView2SecurityOverlayLayoutResult Compute(
        double viewportWidth,
        double viewportHeight,
        SecurityRect webBounds,
        double addressBarHeight,
        bool isInputWarningVisible,
        double inputBannerHeight,
        double warningCardDesiredWidth,
        double warningCardDesiredHeight)
    {
        if (!IsPositiveFinite(viewportWidth) || !IsPositiveFinite(viewportHeight) || webBounds.IsEmpty)
        {
            return default;
        }

        var visibleWeb = Intersect(webBounds, new SecurityRect(0, 0, viewportWidth, viewportHeight));
        if (visibleWeb.IsEmpty)
        {
            return default;
        }

        var barHeight = Math.Clamp(
            IsPositiveFinite(addressBarHeight) ? addressBarHeight : DefaultAddressBarHeight,
            0,
            viewportHeight);

        var effectiveBannerHeight = isInputWarningVisible
            ? Math.Clamp(
                IsPositiveFinite(inputBannerHeight) ? inputBannerHeight : DefaultInputBannerHeight,
                0,
                Math.Max(0, viewportHeight - barHeight))
            : 0;

        var barWidth = Math.Clamp(visibleWeb.Width, Math.Min(MinAddressBarWidth, viewportWidth), viewportWidth);
        var barX = Math.Clamp(visibleWeb.Left, 0, Math.Max(0, viewportWidth - barWidth));
        // 优先紧贴网页区域上方显示以避免遮挡内容；顶部空间不足时向下钳制到视口顶部可见区域内。
        var barY = Math.Clamp(visibleWeb.Top - barHeight, 0, Math.Max(0, viewportHeight - barHeight - effectiveBannerHeight));
        var addressBarBounds = new SecurityRect(barX, barY, barWidth, barHeight);

        SecurityRect inputBannerBounds = default;
        if (isInputWarningVisible)
        {
            var bannerWidth = Math.Clamp(visibleWeb.Width, Math.Min(MinInputBannerWidth, viewportWidth), viewportWidth);
            var bannerX = Math.Clamp(visibleWeb.Left, 0, Math.Max(0, viewportWidth - bannerWidth));
            var bannerY = Math.Clamp(addressBarBounds.Bottom, 0, Math.Max(0, viewportHeight - effectiveBannerHeight));
            inputBannerBounds = new SecurityRect(bannerX, bannerY, bannerWidth, effectiveBannerHeight);
        }

        var desiredCardWidth = IsPositiveFinite(warningCardDesiredWidth) ? warningCardDesiredWidth : MinWarningCardWidth;
        var cardWidth = Math.Clamp(
            Math.Max(visibleWeb.Width, desiredCardWidth),
            Math.Min(MinWarningCardWidth, viewportWidth),
            viewportWidth);

        var cardHeight = Math.Clamp(
            IsPositiveFinite(warningCardDesiredHeight) ? warningCardDesiredHeight : DefaultWarningCardHeight,
            0,
            viewportHeight);

        // 优先放置在地址栏下方；当地址栏下方剩余高度不足时允许覆盖全视口高度，确保警告条不被裁剪。
        var availableTop = viewportHeight - addressBarBounds.Bottom >= cardHeight ? addressBarBounds.Bottom : 0;
        var contentTop = Math.Max(visibleWeb.Top, availableTop);
        var contentHeight = Math.Max(0, visibleWeb.Bottom - contentTop);
        var preferredCenterX = visibleWeb.Left + visibleWeb.Width / 2;
        var preferredCenterY = contentHeight > 0
            ? contentTop + contentHeight / 2
            : availableTop + (viewportHeight - availableTop) / 2;

        var cardX = Math.Clamp(preferredCenterX - cardWidth / 2, 0, Math.Max(0, viewportWidth - cardWidth));
        var cardY = Math.Clamp(preferredCenterY - cardHeight / 2, availableTop, Math.Max(availableTop, viewportHeight - cardHeight));
        var warningCardBounds = new SecurityRect(cardX, cardY, cardWidth, cardHeight);

        var webBelowBar = Intersect(
            visibleWeb,
            new SecurityRect(0, availableTop, viewportWidth, Math.Max(0, viewportHeight - availableTop)));
        var scrimBounds = webBelowBar.IsEmpty
            ? warningCardBounds
            : Union(webBelowBar, warningCardBounds);
        scrimBounds = Intersect(scrimBounds, new SecurityRect(0, 0, viewportWidth, viewportHeight));

        return new WebView2SecurityOverlayLayoutResult(
            IsVisible: true,
            AddressBarBounds: addressBarBounds,
            InputBannerBounds: inputBannerBounds,
            WarningScrimBounds: scrimBounds,
            WarningCardBounds: warningCardBounds);
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;

    private static SecurityRect Intersect(SecurityRect a, SecurityRect b)
    {
        var left = Math.Max(a.Left, b.Left);
        var top = Math.Max(a.Top, b.Top);
        var right = Math.Min(a.Right, b.Right);
        var bottom = Math.Min(a.Bottom, b.Bottom);
        return right > left && bottom > top
            ? new SecurityRect(left, top, right - left, bottom - top)
            : default;
    }

    private static SecurityRect Union(SecurityRect a, SecurityRect b)
    {
        if (a.IsEmpty)
        {
            return b;
        }

        if (b.IsEmpty)
        {
            return a;
        }

        var left = Math.Min(a.Left, b.Left);
        var top = Math.Min(a.Top, b.Top);
        var right = Math.Max(a.Right, b.Right);
        var bottom = Math.Max(a.Bottom, b.Bottom);
        return new SecurityRect(left, top, right - left, bottom - top);
    }
}

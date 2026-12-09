namespace OhMyLockScreen.Helpers.UI;

/// <summary>管理可交互 WebView2 组件的安全提示状态流转。</summary>
internal sealed class WebView2SecurityState
{
    private readonly HashSet<string> _acknowledgedOrigins = new(StringComparer.OrdinalIgnoreCase);
    private bool _isPointerInside;
    private bool _isDomInputActive;
    private bool _isKeyboardTriggeredBanner;
    private bool _isInputBannerDismissedForCurrentInput;

    public string CurrentHost { get; private set; } = string.Empty;

    public string CurrentOriginKey { get; private set; } = string.Empty;

    public bool IsInteractionWarningVisible { get; private set; }

    public bool IsInputWarningVisible { get; private set; }

    public bool IsCurrentOriginAcknowledged =>
        !string.IsNullOrEmpty(CurrentOriginKey) && _acknowledgedOrigins.Contains(CurrentOriginKey);

    public bool UpdateAddress(Uri? address, string? displayHostOverride = null)
    {
        var host = !string.IsNullOrWhiteSpace(displayHostOverride)
            ? displayHostOverride.Trim()
            : FormatDisplayHost(address);
        var originKey = FormatOriginKey(address);
        var hostChanged = !string.Equals(CurrentHost, host, StringComparison.Ordinal);
        var originChanged = !string.Equals(CurrentOriginKey, originKey, StringComparison.OrdinalIgnoreCase);

        if (!hostChanged && !originChanged)
        {
            return false;
        }

        CurrentHost = host;
        CurrentOriginKey = originKey;

        if (originChanged)
        {
            _isDomInputActive = false;
            _isKeyboardTriggeredBanner = false;
            _isInputBannerDismissedForCurrentInput = false;
            IsInputWarningVisible = false;

            if (string.IsNullOrEmpty(originKey) || IsCurrentOriginAcknowledged)
            {
                IsInteractionWarningVisible = false;
            }
            else if (_isPointerInside)
            {
                IsInteractionWarningVisible = true;
            }
        }

        return true;
    }

    /// <summary>指针移入或触摸点击进入可交互区域时调用；若新触发了警告则返回 true。</summary>
    public bool OnPointerEnteredOrPressed()
    {
        _isPointerInside = true;
        if (IsInteractionWarningVisible || string.IsNullOrEmpty(CurrentOriginKey) || IsCurrentOriginAcknowledged)
        {
            return false;
        }

        IsInteractionWarningVisible = true;
        return true;
    }

    public void OnPointerExited()
    {
        _isPointerInside = false;
    }

    public bool AcknowledgeInteractionWarning()
    {
        if (!string.IsNullOrEmpty(CurrentOriginKey))
        {
            _acknowledgedOrigins.Add(CurrentOriginKey);
        }

        if (!IsInteractionWarningVisible)
        {
            return false;
        }

        IsInteractionWarningVisible = false;
        return true;
    }

    public bool OnInputStateChanged(bool isInputActive)
    {
        var previous = IsInputWarningVisible;
        if (isInputActive)
        {
            if (!_isDomInputActive)
            {
                _isDomInputActive = true;
                _isInputBannerDismissedForCurrentInput = false;
                IsInputWarningVisible = true;
            }
            else if (!_isInputBannerDismissedForCurrentInput)
            {
                IsInputWarningVisible = true;
            }
        }
        else
        {
            var wasDomInputActive = _isDomInputActive;
            _isDomInputActive = false;
            _isInputBannerDismissedForCurrentInput = false;

            if (wasDomInputActive)
            {
                _isKeyboardTriggeredBanner = false;
                IsInputWarningVisible = false;
            }
            else if (!_isKeyboardTriggeredBanner)
            {
                IsInputWarningVisible = false;
            }
        }

        return IsInputWarningVisible != previous;
    }

    public bool OnKeyboardInputReceived()
    {
        var previous = IsInputWarningVisible;
        _isKeyboardTriggeredBanner = true;
        _isInputBannerDismissedForCurrentInput = false;
        IsInputWarningVisible = true;
        return IsInputWarningVisible != previous;
    }

    public bool OnFocusLost()
    {
        var previous = IsInputWarningVisible;
        _isDomInputActive = false;
        _isKeyboardTriggeredBanner = false;
        _isInputBannerDismissedForCurrentInput = false;
        IsInputWarningVisible = false;
        return IsInputWarningVisible != previous;
    }

    public bool DismissInputWarning()
    {
        var previous = IsInputWarningVisible;
        _isKeyboardTriggeredBanner = false;
        if (_isDomInputActive)
        {
            _isInputBannerDismissedForCurrentInput = true;
        }

        IsInputWarningVisible = false;
        return IsInputWarningVisible != previous;
    }

    public void Reset()
    {
        _acknowledgedOrigins.Clear();
        _isPointerInside = false;
        _isDomInputActive = false;
        _isKeyboardTriggeredBanner = false;
        _isInputBannerDismissedForCurrentInput = false;
        CurrentHost = string.Empty;
        CurrentOriginKey = string.Empty;
        IsInteractionWarningVisible = false;
        IsInputWarningVisible = false;
    }

    internal static string FormatDisplayHost(Uri? address)
    {
        if (address == null || string.IsNullOrEmpty(address.Host))
        {
            return string.Empty;
        }

        return address.IsDefaultPort ? address.Host : address.Authority;
    }

    internal static string FormatOriginKey(Uri? address)
    {
        if (address == null || string.IsNullOrEmpty(address.Host))
        {
            return string.Empty;
        }

        return $"{address.Scheme}://{address.Authority}".ToLowerInvariant();
    }
}

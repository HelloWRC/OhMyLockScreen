using System.Text;
using OhMyLockScreen.Models.Display;

namespace OhMyLockScreen.Services.Display;

public enum MonitorMatchTier
{
    ExactDevicePath = 1,
    EdidSerial = 2,
    EdidModelAndName = 3,
    FallbackMetadata = 4
}

public readonly record struct MonitorMatchResult(int ItemIndex, MonitorMatchTier Tier);

/// <summary>四级独占匹配算法，在重启、编号重排、同型号双屏与端口变更下稳定关联显示器与绑定项。</summary>
public static class MonitorIdentityMatcher
{
    public static Dictionary<int, MonitorMatchResult> Match<TItem>(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        IReadOnlyList<TItem> items,
        Func<TItem, MonitorIdentity> identitySelector)
    {
        var matches = new Dictionary<int, MonitorMatchResult>(monitors.Count);
        if (monitors.Count == 0 || items.Count == 0)
        {
            return matches;
        }

        var claimedItems = new bool[items.Count];

        // Tier 1: Exact normalized PnP DevicePath (distinguishes identical models on different ports).
        MatchPass(monitors, items, identitySelector, matches, claimedItems, MonitorMatchTier.ExactDevicePath, IsExactDevicePathMatch);

        // Tier 2a: EDID Manufacturer + Product + Serial Number (handles moving the same monitor to another port/dock).
        MatchPass(monitors, items, identitySelector, matches, claimedItems, MonitorMatchTier.EdidSerial, IsEdidSerialMatch);

        // Tier 2b: EDID Manufacturer + Product + FriendlyName (handles port/dock changes for monitors without EDID serial).
        MatchPass(monitors, items, identitySelector, matches, claimedItems, MonitorMatchTier.EdidModelAndName, IsEdidModelAndNameMatch);

        // Tier 3: Fallback for virtual/RDP displays lacking both DevicePath and EDID.
        MatchPass(monitors, items, identitySelector, matches, claimedItems, MonitorMatchTier.FallbackMetadata, IsFallbackMatch);

        return matches;
    }

    /// <summary>从标准 128 字节 EDID 块提取唯一序列号（优先读取 0xFF ASCII 序列号描述符，回退至 12-15 字节数字序列号）。</summary>
    public static string? ParseEdidSerialNumber(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128)
        {
            return null;
        }

        // Standard 18-byte descriptor blocks at offsets 54, 72, 90, 108.
        for (var offset = 54; offset <= 108; offset += 18)
        {
            // Display descriptor: bytes 0..2 are 0x00, byte 3 is tag (0xFF = Display Product Serial Number).
            if (edid[offset] == 0 && edid[offset + 1] == 0 && edid[offset + 2] == 0 && edid[offset + 3] == 0xFF)
            {
                var raw = edid.Slice(offset + 5, 13);
                var length = raw.Length;
                for (var i = 0; i < raw.Length; i++)
                {
                    if (raw[i] is 0x0A or 0x00)
                    {
                        length = i;
                        break;
                    }
                }

                if (length > 0)
                {
                    var text = Encoding.ASCII.GetString(raw[..length]).Trim();
                    if (!string.IsNullOrWhiteSpace(text) && !IsPlaceholderSerial(text))
                    {
                        return MonitorIdentity.NormalizeSerial(text);
                    }
                }
            }
        }

        // Fallback: 4-byte little-endian numeric serial at bytes 12..15.
        uint numericSerial = (uint)(edid[12] | (edid[13] << 8) | (edid[14] << 16) | (edid[15] << 24));
        if (numericSerial != 0 && numericSerial != 0x01010101 && numericSerial != uint.MaxValue)
        {
            return $"EDID:{numericSerial:X8}";
        }

        return null;
    }

    private static bool IsPlaceholderSerial(string serial)
    {
        var allZeroOrPlaceholder = true;
        foreach (var ch in serial)
        {
            if (ch is not ('0' or '?' or '-' or '_' or ' '))
            {
                allZeroOrPlaceholder = false;
                break;
            }
        }

        return allZeroOrPlaceholder
            || string.Equals(serial, "1234567890123", StringComparison.Ordinal)
            || string.Equals(serial, "0123456789", StringComparison.Ordinal);
    }

    private static void MatchPass<TItem>(
        IReadOnlyList<DisplayMonitorInfo> monitors,
        IReadOnlyList<TItem> items,
        Func<TItem, MonitorIdentity> identitySelector,
        Dictionary<int, MonitorMatchResult> matches,
        bool[] claimedItems,
        MonitorMatchTier tier,
        Func<MonitorIdentity, MonitorIdentity, bool> predicate)
    {
        for (var monitorIndex = 0; monitorIndex < monitors.Count; monitorIndex++)
        {
            if (matches.ContainsKey(monitorIndex))
            {
                continue;
            }

            var live = monitors[monitorIndex].Identity;
            for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
            {
                if (claimedItems[itemIndex])
                {
                    continue;
                }

                var stored = identitySelector(items[itemIndex]);
                if (stored == null)
                {
                    continue;
                }

                if (predicate(live, stored))
                {
                    matches[monitorIndex] = new MonitorMatchResult(itemIndex, tier);
                    claimedItems[itemIndex] = true;
                    break;
                }
            }
        }
    }

    private static bool IsExactDevicePathMatch(MonitorIdentity live, MonitorIdentity stored)
    {
        var livePath = MonitorIdentity.NormalizeDevicePath(live.DevicePath);
        var storedPath = MonitorIdentity.NormalizeDevicePath(stored.DevicePath);
        return livePath.Length > 0 && string.Equals(livePath, storedPath, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEdidSerialMatch(MonitorIdentity live, MonitorIdentity stored)
    {
        if (!live.HasEdidIds || !stored.HasEdidIds)
        {
            return false;
        }

        var liveSerial = MonitorIdentity.NormalizeSerial(live.EdidSerialNumber);
        var storedSerial = MonitorIdentity.NormalizeSerial(stored.EdidSerialNumber);
        return liveSerial != null
            && storedSerial != null
            && live.EdidManufacturerId == stored.EdidManufacturerId
            && live.EdidProductCodeId == stored.EdidProductCodeId
            && string.Equals(liveSerial, storedSerial, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsEdidModelAndNameMatch(MonitorIdentity live, MonitorIdentity stored)
    {
        if (!live.HasEdidIds || !stored.HasEdidIds)
        {
            return false;
        }

        // If both sides have valid but different EDID serials, they are distinct physical units of the same model.
        var liveSerial = MonitorIdentity.NormalizeSerial(live.EdidSerialNumber);
        var storedSerial = MonitorIdentity.NormalizeSerial(stored.EdidSerialNumber);
        if (liveSerial != null && storedSerial != null
            && !string.Equals(liveSerial, storedSerial, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (live.EdidManufacturerId != stored.EdidManufacturerId
            || live.EdidProductCodeId != stored.EdidProductCodeId)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(live.FriendlyName) && !string.IsNullOrWhiteSpace(stored.FriendlyName))
        {
            return string.Equals(live.FriendlyName.Trim(), stored.FriendlyName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        return true;
    }

    private static bool IsFallbackMatch(MonitorIdentity live, MonitorIdentity stored)
    {
        // Only fall back when hardware identity is absent on at least one side.
        if (live.HasEdidIds && stored.HasEdidIds)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(live.DevicePath) && !string.IsNullOrWhiteSpace(stored.DevicePath))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(live.ConnectorSignature)
            && !string.IsNullOrWhiteSpace(stored.ConnectorSignature)
            && string.Equals(live.ConnectorSignature, stored.ConnectorSignature, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(live.FriendlyName)
            && !string.IsNullOrWhiteSpace(stored.FriendlyName)
            && string.Equals(live.FriendlyName.Trim(), stored.FriendlyName.Trim(), StringComparison.OrdinalIgnoreCase)
            && live.LastKnownWidth == stored.LastKnownWidth
            && live.LastKnownHeight == stored.LastKnownHeight)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(live.FallbackDeviceName)
            && !string.IsNullOrWhiteSpace(stored.FallbackDeviceName)
            && string.Equals(live.FallbackDeviceName, stored.FallbackDeviceName, StringComparison.OrdinalIgnoreCase);
    }
}

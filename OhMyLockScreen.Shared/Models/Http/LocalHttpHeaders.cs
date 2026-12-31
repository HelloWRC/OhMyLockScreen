using System.Collections;
using System.Globalization;

namespace OhMyLockScreen.Shared.Models.Http;

public sealed class LocalHttpHeaders : IEnumerable<KeyValuePair<string, IReadOnlyList<string>>>
{
    private readonly Dictionary<string, List<string>> _headers = new(StringComparer.OrdinalIgnoreCase);

    public long? ContentLength
    {
        get => TryGetSingleValue("Content-Length", out var raw) &&
               long.TryParse(raw?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? length
            : null;
        set
        {
            if (value.HasValue)
            {
                Set("Content-Length", value.Value.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                Remove("Content-Length");
            }
        }
    }

    public string? ContentType
    {
        get => GetFirstOrDefault("Content-Type");
        set
        {
            if (value is null)
            {
                Remove("Content-Type");
            }
            else
            {
                Set("Content-Type", value);
            }
        }
    }

    public void Add(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        if (!_headers.TryGetValue(name, out var list))
        {
            list = [];
            _headers[name] = list;
        }

        list.Add(value);
    }

    public void Set(string name, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(value);

        _headers[name] = [value];
    }

    public bool Remove(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return _headers.Remove(name);
    }

    public void Clear() => _headers.Clear();

    public bool TryGetValues(string name, out IReadOnlyList<string> values)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (_headers.TryGetValue(name, out var list) && list.Count > 0)
        {
            values = list;
            return true;
        }

        values = [];
        return false;
    }

    public IReadOnlyList<string> GetValues(string name)
    {
        return TryGetValues(name, out var values) ? values : [];
    }

    public string? GetFirstOrDefault(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return _headers.TryGetValue(name, out var list) && list.Count > 0 ? list[0] : null;
    }

    public bool TryGetSingleValue(string name, out string? value)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (_headers.TryGetValue(name, out var list) && list.Count == 1)
        {
            value = list[0];
            return true;
        }

        value = null;
        return false;
    }

    public IEnumerator<KeyValuePair<string, IReadOnlyList<string>>> GetEnumerator()
    {
        foreach (var (key, value) in _headers)
        {
            yield return new KeyValuePair<string, IReadOnlyList<string>>(key, value);
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

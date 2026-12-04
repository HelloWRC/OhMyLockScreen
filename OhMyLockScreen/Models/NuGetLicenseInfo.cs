using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace OhMyLockScreen.Models;

public sealed partial class NuGetLicenseInfo : ObservableObject
{
    private const string DeprecatedLicenseUrlHttps = "https://aka.ms/deprecateLicenseUrl";
    private const string DeprecatedLicenseUrlHttp = "http://aka.ms/deprecateLicenseUrl";

    [ObservableProperty]
    private string _packageId = string.Empty;

    [ObservableProperty]
    private string _packageVersion = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProjectUri), nameof(HasProjectUri), nameof(HasAnyDetail), nameof(ShowDetails))]
    private string? _packageProjectUrl;

    [ObservableProperty]
    private string _authors = string.Empty;

    [ObservableProperty]
    private string? _description;

    [ObservableProperty]
    private string? _copyright;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLicenseUri), nameof(HasLicenseTextOnly), nameof(LicenseDisplayText), nameof(HasAnyDetail), nameof(ShowDetails))]
    private string? _license;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LicenseUri), nameof(HasLicenseUri), nameof(HasLicenseTextOnly), nameof(HasAnyDetail), nameof(ShowDetails))]
    private string? _licenseUrl;

    [ObservableProperty]
    private int _licenseInformationOrigin;

    [ObservableProperty]
    [property: JsonIgnore]
    [NotifyPropertyChangedFor(nameof(ShowDetails))]
    private bool _isSelected;

    [JsonIgnore]
    public Uri? ProjectUri => TryParseHttpUri(PackageProjectUrl);

    [JsonIgnore]
    public bool HasProjectUri => ProjectUri is not null;

    [JsonIgnore]
    public Uri? LicenseUri => IsDeprecatedLicenseUrl(LicenseUrl) ? null : TryParseHttpUri(LicenseUrl);

    [JsonIgnore]
    public bool HasLicenseUri => LicenseUri is not null && !string.IsNullOrWhiteSpace(License);

    [JsonIgnore]
    public bool HasLicenseTextOnly => LicenseUri is null && !string.IsNullOrWhiteSpace(License);

    [JsonIgnore]
    public string LicenseDisplayText => string.IsNullOrWhiteSpace(License) ? string.Empty : $"许可证：{License}";

    [JsonIgnore]
    public bool HasAnyDetail => HasProjectUri || HasLicenseUri || HasLicenseTextOnly;

    [JsonIgnore]
    public bool ShowDetails => IsSelected && HasAnyDetail;

    private static bool IsDeprecatedLicenseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim().TrimEnd('/');
        return string.Equals(trimmed, DeprecatedLicenseUrlHttps, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, DeprecatedLicenseUrlHttp, StringComparison.OrdinalIgnoreCase);
    }

    private static Uri? TryParseHttpUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }
}

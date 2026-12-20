using CommunityToolkit.Mvvm.ComponentModel;
using OhMyLockScreen.Core.Plugins;
using OhMyLockScreen.Core.Plugins.Market;

namespace OhMyLockScreen.ViewModels;

public sealed partial class PluginItemViewModel : ObservableObject
{
    public PluginItemViewModel(PluginInfo? local, PluginManifest? pending, MarketPlugin? market, bool inMarket)
    {
        Local = local;
        Market = market;
        InMarket = inMarket;
        Manifest = inMarket ? market!.Manifest : local?.Manifest ?? pending!;
        ApiIncompatibilityReason = inMarket ? market!.ApiIncompatibilityReason ?? "" : "";
        Icon = inMarket || local == null ? market?.Icon : GetLocalIcon(local) ?? market?.Icon;
        HasUpdate = market != null && local != null && market.IsUpdateFor(local.Manifest);
        RequiresRestart = pending != null || local?.RestartRequired == true;
        CanInstall = market is { IsApiCompatible: true } && !RequiresRestart && (local == null || HasUpdate);
        Status = local?.IsUninstalling == true ? "待移除" :
            pending != null ? $"待安装 {pending.Version}" :
            local?.Error != null ? "加载失败" :
            local?.IsEnabled == false ? "已禁用" :
            local?.IsLoaded == true ? "已加载" :
            local != null ? "未加载" : "未安装";
        if (inMarket && local != null && !RequiresRestart) Status += $" {local.Manifest.Version}";
        if (RequiresRestart) Status += " · 重启后生效";
        else if (HasUpdate) Status += $" · 可更新至 {market!.Manifest.Version}";
    }

    public PluginInfo? Local { get; }
    public MarketPlugin? Market { get; }
    public bool InMarket { get; }
    public PluginManifest Manifest { get; }
    public Uri? Icon { get; }
    public Uri? ReadmeUri => InMarket ? Market?.Readme : null;
    public bool HasIcon => Icon != null;
    public string Error => Local?.Error ?? "";
    public bool HasError => !string.IsNullOrWhiteSpace(Error);
    public bool HasWebsite => PluginMarketClient.IsWebAddress(Manifest.Url);
    public bool IsInstalled => Local != null;
    public bool IsEnabled => Local?.IsEnabled == true;
    public bool IsUninstalling => Local?.IsUninstalling == true;
    public bool IsLoaded => Local?.IsLoaded == true;
    public double RowOpacity => IsInstalled && !IsLoaded ? 0.75 : 1;
    public bool HasMarket => Market != null;
    public string ApiIncompatibilityReason { get; }
    public bool IsApiIncompatible => ApiIncompatibilityReason.Length != 0;
    public bool HasUpdate { get; }
    public bool RequiresRestart { get; }
    public bool CanInstall { get; }
    public bool ShowInstallButton => InMarket && !IsInstalled && !RequiresRestart;
    public bool CanUpdate => CanInstall && IsInstalled;
    public bool ShowPendingActions => CanUpdate || RequiresRestart;
    public bool IsInstallActionEnabled => CanInstall && !IsDownloading;
    public bool HasDownloadError => !string.IsNullOrEmpty(DownloadError);
    public bool CanToggle => Local?.IsUninstalling == false && !string.IsNullOrEmpty(Local.Manifest.Version);
    public bool HasFutariNo => !string.IsNullOrWhiteSpace(Local?.Manifest.FutarinoAssemblyEntrance);
    public string Status { get; }
    public string PublisherAndVersion => string.Join("  ·  ", new[] { Manifest.Author, Manifest.Version }
        .Where(value => !string.IsNullOrWhiteSpace(value)));
    public string Compatibility => $"插件 API {Manifest.ApiVersion} · 当前支持 {PluginManifest.CurrentApiVersion}";
    public string Statistics => Market == null ? "" : $"{Market.DownloadCount:N0} 次下载 · {Market.StarsCount:N0} 个星标";
    public string DownloadCountText => FormatCount(Market?.DownloadCount ?? 0);
    public string StarCountText => FormatCount(Market?.StarsCount ?? 0);
    public string Source => Market == null ? "" : new Uri(Market.Source.Url).Host;
    public string Metadata => string.Join(Environment.NewLine,
        new[] { Manifest.Name, Manifest.Id, Compatibility, Source, Manifest.License }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string InstallLabel => HasUpdate ? "更新" : "安装";
    public string RemoveLabel => IsUninstalling ? "撤销移除" : "移除";
    public FluentIcons.Common.Icon RemoveIcon => IsUninstalling ? FluentIcons.Common.Icon.ArrowUndo : FluentIcons.Common.Icon.Delete;

    public string[] DetailTabs => HasError ? ["概览", "错误信息", "依赖项"] : ["概览", "依赖项"];
    public bool ShowOverview => DetailTabIndex <= 0;
    public bool ShowError => HasError && DetailTabIndex == 1;
    public bool ShowDependencies => DetailTabIndex == (HasError ? 2 : 1);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowOverview), nameof(ShowError), nameof(ShowDependencies))]
    private int _detailTabIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstallActionEnabled))]
    private bool _isDownloading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDownloadError))]
    private string _downloadError = "";

    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private bool _isLoadingReadme = true;
    [ObservableProperty] private string _readme = "";
    [ObservableProperty] private string _authorization = "正在查询…";
    [ObservableProperty] private bool _canManageAuthorization;

    partial void OnReadmeChanged(string value) => IsLoadingReadme = false;

    private static string FormatCount(long value) => value switch
    {
        < 1_000 => value.ToString(),
        < 1_000_000 => $"{Math.Round(value / 1_000d, 1)}K",
        < 1_000_000_000 => $"{Math.Round(value / 1_000_000d, 1)}M",
        _ => $"{Math.Round(value / 1_000_000_000d, 1)}B"
    };

    public bool Matches(string filter) =>
        Manifest.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Manifest.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
        Manifest.Description?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true;

    private static Uri? GetLocalIcon(PluginInfo local)
    {
        try
        {
            if (!File.Exists(PluginFiles.Resolve(local.DirectoryPath, local.Manifest.Icon))) return null;
            var icon = string.Join("/", local.Manifest.Icon.Split('/', '\\').Select(Uri.EscapeDataString));
            return new Uri($"ms-appdata:///local/Plugins/{local.Manifest.Id}/{icon}");
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public sealed class PluginSourceEditor
{
    public string Url { get; set; } = "";
    public string[] Mirrors { get; init; } = [];
    public bool HasMirrors => Mirrors.Length > 0;
    public string? Mirror { get; set; }
}

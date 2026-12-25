using System.ComponentModel;
using OhMyLockScreen.Models.Display;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Models.Scene;

namespace OhMyLockScreen.Services.Display;

/// <summary>多显示器稳定场景绑定与命名配置方案的核心实现。</summary>
public sealed class MonitorSceneBindingService : IMonitorSceneBindingService, IDisposable
{
    private readonly object _sync = new();
    private readonly SettingsService _settings;
    private readonly ISceneService _scenes;
    private readonly IDisplayTopologyService _topology;
    private bool _suppressActiveSceneSync;
    private bool _disposed;

    public event EventHandler? BindingsChanged;
    public event EventHandler? ProfilesChanged;

    public MonitorSceneBindingService(
        SettingsService settings,
        ISceneService scenes,
        IDisplayTopologyService topology)
    {
        _settings = settings;
        _scenes = scenes;
        _topology = topology;

        _settings.PropertyChanged += OnSettingsServicePropertyChanged;
        _scenes.ActiveSceneChanged += OnActiveSceneChanged;
    }

    public bool IsMultiMonitorMode => _topology.GetMonitors().Count > 1;

    public IReadOnlyList<DisplayMonitorInfo> GetMonitors() => _topology.GetMonitors();

    public bool HasAnyConfiguredSecondaryBinding(IReadOnlyList<DisplayMonitorInfo>? monitors = null)
    {
        var currentMonitors = monitors ?? _topology.GetMonitors();
        if (currentMonitors.Count <= 1)
        {
            return false;
        }

        var resolved = ResolveAllMonitorScenes(currentMonitors);
        foreach (var monitor in currentMonitors)
        {
            if (!monitor.IsPrimary && resolved.TryGetValue(monitor.DeviceName, out var sceneId) && sceneId is not null)
            {
                return true;
            }
        }

        lock (_sync)
        {
            // Keep secondary manager active when user has saved secondary bindings so hot-plugging during lock still works.
            var bindings = _settings.Settings.MonitorSceneBindings;
            var matches = MonitorIdentityMatcher.Match(currentMonitors, bindings, static b => b.Monitor);
            var primaryIndex = FindPrimaryIndex(currentMonitors);
            var primaryBoundIndex = primaryIndex >= 0 && matches.TryGetValue(primaryIndex, out var primaryMatch)
                ? primaryMatch.ItemIndex
                : -1;

            for (var i = 0; i < bindings.Count; i++)
            {
                if (i != primaryBoundIndex && bindings[i].SceneId is { } id && id != Guid.Empty && SceneExists(id))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public Guid ResolvePrimarySceneId(IReadOnlyList<DisplayMonitorInfo>? monitors = null)
    {
        var currentMonitors = monitors ?? _topology.GetMonitors();
        if (currentMonitors.Count <= 1)
        {
            return _scenes.ActiveSceneId;
        }

        var primary = currentMonitors.FirstOrDefault(static m => m.IsPrimary);
        if (primary == null)
        {
            return _scenes.ActiveSceneId;
        }

        return ResolveSceneId(primary, currentMonitors) ?? _scenes.ActiveSceneId;
    }

    public Guid? ResolveSceneId(DisplayMonitorInfo monitor, IReadOnlyList<DisplayMonitorInfo>? monitors = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        var currentMonitors = monitors ?? _topology.GetMonitors();
        var resolved = ResolveAllMonitorScenes(currentMonitors);
        if (resolved.TryGetValue(monitor.DeviceName, out var sceneId))
        {
            return sceneId;
        }

        return monitor.IsPrimary ? _scenes.ActiveSceneId : null;
    }

    public IReadOnlyDictionary<string, Guid?> ResolveAllMonitorScenes(IReadOnlyList<DisplayMonitorInfo>? monitors = null)
    {
        var currentMonitors = monitors ?? _topology.GetMonitors();
        var result = new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        if (currentMonitors.Count == 0)
        {
            return result;
        }

        if (currentMonitors.Count == 1)
        {
            result[currentMonitors[0].DeviceName] = _scenes.ActiveSceneId;
            return result;
        }

        List<MonitorSceneBinding>? healedBindings = null;

        lock (_sync)
        {
            var bindings = _settings.Settings.MonitorSceneBindings;
            var matches = MonitorIdentityMatcher.Match(currentMonitors, bindings, static b => b.Monitor);

            for (var i = 0; i < currentMonitors.Count; i++)
            {
                var monitor = currentMonitors[i];
                Guid? resolvedSceneId = null;

                if (matches.TryGetValue(i, out var match))
                {
                    var binding = bindings[match.ItemIndex];
                    if (binding.SceneId is { } candidate && candidate != Guid.Empty && SceneExists(candidate))
                    {
                        resolvedSceneId = candidate;
                    }

                    if (!_settings.ReadOnly && ShouldHealIdentity(binding.Monitor, monitor.Identity, match.Tier))
                    {
                        healedBindings ??= bindings.Select(static b => b.Clone()).ToList();
                        MergeIdentityInto(healedBindings[match.ItemIndex].Monitor, monitor.Identity);
                    }
                }

                if (monitor.IsPrimary && resolvedSceneId == null)
                {
                    resolvedSceneId = _scenes.ActiveSceneId;
                }

                result[monitor.DeviceName] = resolvedSceneId;
            }

            if (healedBindings != null)
            {
                _settings.Settings.MonitorSceneBindings = healedBindings;
            }
        }

        return result;
    }

    public void SetMonitorScene(DisplayMonitorInfo monitor, Guid sceneId)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (_settings.ReadOnly)
        {
            throw new InvalidOperationException("桌面预览不能修改显示器场景绑定。");
        }

        if (sceneId == Guid.Empty)
        {
            throw new ArgumentException("场景标识不能为空。", nameof(sceneId));
        }

        // Validate that the target scene file is readable before persisting the binding.
        _ = _scenes.Load(sceneId);

        var currentMonitors = _topology.GetMonitors();
        lock (_sync)
        {
            var updated = _settings.Settings.MonitorSceneBindings.Select(static b => b.Clone()).ToList();
            var matchedIndex = FindMatchingBindingIndex(monitor, currentMonitors, updated);
            if (matchedIndex >= 0)
            {
                MergeIdentityInto(updated[matchedIndex].Monitor, monitor.Identity);
                updated[matchedIndex].SceneId = sceneId;
            }
            else
            {
                updated.Add(new MonitorSceneBinding
                {
                    Monitor = monitor.Identity.Clone(),
                    SceneId = sceneId
                });
            }

            _settings.Settings.MonitorSceneBindings = updated;
        }

        if (monitor.IsPrimary)
        {
            SetActiveSceneWithoutFeedback(sceneId);
        }

        BindingsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearMonitorScene(DisplayMonitorInfo monitor)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        if (_settings.ReadOnly)
        {
            throw new InvalidOperationException("桌面预览不能修改显示器场景绑定。");
        }

        if (monitor.IsPrimary)
        {
            throw new InvalidOperationException("主显示器必须保留一个锁屏场景。");
        }

        var currentMonitors = _topology.GetMonitors();
        var changed = false;
        lock (_sync)
        {
            var updated = _settings.Settings.MonitorSceneBindings.Select(static b => b.Clone()).ToList();
            var matchedIndex = FindMatchingBindingIndex(monitor, currentMonitors, updated);
            if (matchedIndex >= 0)
            {
                updated.RemoveAt(matchedIndex);
                _settings.Settings.MonitorSceneBindings = updated;
                changed = true;
            }
        }

        if (changed)
        {
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RemoveBindingsForScene(Guid sceneId)
    {
        if (_settings.ReadOnly || sceneId == Guid.Empty)
        {
            return;
        }

        var changed = false;
        lock (_sync)
        {
            var current = _settings.Settings.MonitorSceneBindings;
            var filtered = current
                .Where(b => b.SceneId != sceneId)
                .Select(static b => b.Clone())
                .ToList();

            if (filtered.Count != current.Count)
            {
                _settings.Settings.MonitorSceneBindings = filtered;
                changed = true;
            }
        }

        if (changed)
        {
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public IReadOnlyList<MonitorBindingProfile> GetProfiles()
    {
        lock (_sync)
        {
            return _settings.Settings.MonitorBindingProfiles
                .Select(static p => p.Clone())
                .ToArray();
        }
    }

    public MonitorBindingProfile SaveProfile(string name, Guid? overwriteProfileId = null)
    {
        if (_settings.ReadOnly)
        {
            throw new InvalidOperationException("桌面预览不能保存配置方案。");
        }

        var trimmed = name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException("配置方案名称不能为空。", nameof(name));
        }

        var currentMonitors = _topology.GetMonitors();
        var resolved = ResolveAllMonitorScenes(currentMonitors);

        var snapshotBindings = new List<MonitorSceneBinding>(currentMonitors.Count);
        foreach (var monitor in currentMonitors)
        {
            resolved.TryGetValue(monitor.DeviceName, out var sceneId);
            if (monitor.IsPrimary && sceneId == null)
            {
                sceneId = _scenes.ActiveSceneId;
            }

            snapshotBindings.Add(new MonitorSceneBinding
            {
                Monitor = monitor.Identity.Clone(),
                SceneId = sceneId
            });
        }

        MonitorBindingProfile saved;
        lock (_sync)
        {
            var profiles = _settings.Settings.MonitorBindingProfiles
                .Select(static p => p.Clone())
                .ToList();

            var existingIndex = overwriteProfileId is { } targetId && targetId != Guid.Empty
                ? profiles.FindIndex(p => p.Id == targetId)
                : profiles.FindIndex(p => string.Equals(p.Name, trimmed, StringComparison.CurrentCultureIgnoreCase));

            if (existingIndex >= 0)
            {
                profiles[existingIndex].Name = trimmed;
                profiles[existingIndex].Bindings = snapshotBindings;
                saved = profiles[existingIndex].Clone();
            }
            else
            {
                var created = new MonitorBindingProfile
                {
                    Id = Guid.NewGuid(),
                    Name = trimmed,
                    Bindings = snapshotBindings
                };
                profiles.Add(created);
                saved = created.Clone();
            }

            _settings.Settings.MonitorBindingProfiles = profiles;
        }

        ProfilesChanged?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public MonitorProfileLoadResult LoadProfile(Guid profileId)
    {
        if (_settings.ReadOnly)
        {
            throw new InvalidOperationException("桌面预览不能加载配置方案。");
        }

        MonitorBindingProfile? profile;
        lock (_sync)
        {
            profile = _settings.Settings.MonitorBindingProfiles
                .FirstOrDefault(p => p.Id == profileId)
                ?.Clone();
        }

        if (profile == null)
        {
            throw new KeyNotFoundException("找不到指定的配置方案。");
        }

        var currentMonitors = _topology.GetMonitors();
        var profileMatches = MonitorIdentityMatcher.Match(currentMonitors, profile.Bindings, static b => b.Monitor);

        var appliedCount = 0;
        var missingSceneCount = 0;
        Guid? newPrimarySceneId = null;

        lock (_sync)
        {
            var existingBindings = _settings.Settings.MonitorSceneBindings.Select(static b => b.Clone()).ToList();
            var existingMatches = MonitorIdentityMatcher.Match(currentMonitors, existingBindings, static b => b.Monitor);
            var matchedExistingIndices = new HashSet<int>(existingMatches.Values.Select(static m => m.ItemIndex));

            // Preserve saved bindings for disconnected monitors not currently attached.
            var nextBindings = new List<MonitorSceneBinding>();
            for (var i = 0; i < existingBindings.Count; i++)
            {
                if (!matchedExistingIndices.Contains(i))
                {
                    nextBindings.Add(existingBindings[i]);
                }
            }

            var matchedProfileIndices = new HashSet<int>();
            for (var i = 0; i < currentMonitors.Count; i++)
            {
                var monitor = currentMonitors[i];
                if (profileMatches.TryGetValue(i, out var match))
                {
                    matchedProfileIndices.Add(match.ItemIndex);
                    var entry = profile.Bindings[match.ItemIndex];

                    if (entry.SceneId is { } sceneId && sceneId != Guid.Empty)
                    {
                        if (SceneExists(sceneId))
                        {
                            nextBindings.Add(new MonitorSceneBinding
                            {
                                Monitor = monitor.Identity.Clone(),
                                SceneId = sceneId
                            });
                            appliedCount++;
                            if (monitor.IsPrimary)
                            {
                                newPrimarySceneId = sceneId;
                            }
                        }
                        else
                        {
                            missingSceneCount++;
                            if (monitor.IsPrimary)
                            {
                                // Keep current primary scene when the profile's primary scene no longer exists.
                                var fallbackPrimary = _scenes.ActiveSceneId;
                                if (fallbackPrimary != Guid.Empty)
                                {
                                    nextBindings.Add(new MonitorSceneBinding
                                    {
                                        Monitor = monitor.Identity.Clone(),
                                        SceneId = fallbackPrimary
                                    });
                                }
                            }
                        }
                    }
                    else
                    {
                        if (monitor.IsPrimary)
                        {
                            var fallbackPrimary = _scenes.ActiveSceneId;
                            if (fallbackPrimary != Guid.Empty)
                            {
                                nextBindings.Add(new MonitorSceneBinding
                                {
                                    Monitor = monitor.Identity.Clone(),
                                    SceneId = fallbackPrimary
                                });
                            }
                        }
                        else
                        {
                            // Explicit null clears this secondary monitor.
                            appliedCount++;
                        }
                    }
                }
                else if (monitor.IsPrimary)
                {
                    var fallbackPrimary = _scenes.ActiveSceneId;
                    if (fallbackPrimary != Guid.Empty)
                    {
                        nextBindings.Add(new MonitorSceneBinding
                        {
                            Monitor = monitor.Identity.Clone(),
                            SceneId = fallbackPrimary
                        });
                    }
                }
            }

            // Retain valid entries for monitors that are in the profile but currently disconnected.
            var unmatchedProfileMonitorCount = 0;
            for (var i = 0; i < profile.Bindings.Count; i++)
            {
                if (matchedProfileIndices.Contains(i))
                {
                    continue;
                }

                unmatchedProfileMonitorCount++;
                var entry = profile.Bindings[i];
                if (entry.SceneId is { } id && id != Guid.Empty && SceneExists(id))
                {
                    var existingIdx = nextBindings.FindIndex(existing =>
                        !string.IsNullOrEmpty(entry.Monitor.DevicePath)
                        && string.Equals(existing.Monitor.DevicePath, entry.Monitor.DevicePath, StringComparison.OrdinalIgnoreCase));
                    if (existingIdx >= 0)
                    {
                        nextBindings[existingIdx] = entry.Clone();
                    }
                    else
                    {
                        nextBindings.Add(entry.Clone());
                    }
                }
            }

            _settings.Settings.MonitorSceneBindings = nextBindings;

            if (newPrimarySceneId is { } primaryId && primaryId != Guid.Empty)
            {
                SetActiveSceneWithoutFeedback(primaryId);
            }

            BindingsChanged?.Invoke(this, EventArgs.Empty);
            return new MonitorProfileLoadResult(
                profile.Name,
                appliedCount,
                missingSceneCount,
                unmatchedProfileMonitorCount);
        }
    }

    public void DeleteProfile(Guid profileId)
    {
        if (_settings.ReadOnly)
        {
            throw new InvalidOperationException("桌面预览不能删除配置方案。");
        }

        var changed = false;
        lock (_sync)
        {
            var current = _settings.Settings.MonitorBindingProfiles;
            var filtered = current
                .Where(p => p.Id != profileId)
                .Select(static p => p.Clone())
                .ToList();

            if (filtered.Count != current.Count)
            {
                _settings.Settings.MonitorBindingProfiles = filtered;
                changed = true;
            }
        }

        if (changed)
        {
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _settings.PropertyChanged -= OnSettingsServicePropertyChanged;
        _scenes.ActiveSceneChanged -= OnActiveSceneChanged;
    }

    private void OnSettingsServicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SettingsService.Settings))
        {
            BindingsChanged?.Invoke(this, EventArgs.Empty);
            ProfilesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnActiveSceneChanged(object? sender, SceneChangedEventArgs e)
    {
        if (_disposed || _suppressActiveSceneSync || _settings.ReadOnly || !e.IsActivationOnly || e.SceneId == Guid.Empty)
        {
            return;
        }

        // Keep the current primary monitor's explicit binding synchronized if ActiveSceneId was changed externally (e.g., scripting).
        var currentMonitors = _topology.GetMonitors();
        if (currentMonitors.Count <= 1)
        {
            return;
        }

        var primary = currentMonitors.FirstOrDefault(static m => m.IsPrimary);
        if (primary == null)
        {
            return;
        }

        var changed = false;
        lock (_sync)
        {
            var updated = _settings.Settings.MonitorSceneBindings.Select(static b => b.Clone()).ToList();
            var matchedIndex = FindMatchingBindingIndex(primary, currentMonitors, updated);
            if (matchedIndex >= 0 && updated[matchedIndex].SceneId != e.SceneId)
            {
                MergeIdentityInto(updated[matchedIndex].Monitor, primary.Identity);
                updated[matchedIndex].SceneId = e.SceneId;
                _settings.Settings.MonitorSceneBindings = updated;
                changed = true;
            }
        }

        if (changed)
        {
            BindingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SetActiveSceneWithoutFeedback(Guid sceneId)
    {
        _suppressActiveSceneSync = true;
        try
        {
            _scenes.SetActive(sceneId);
        }
        finally
        {
            _suppressActiveSceneSync = false;
        }
    }

    private bool SceneExists(Guid sceneId)
    {
        if (sceneId == Guid.Empty)
        {
            return false;
        }

        if (_scenes.TryGetCachedSceneInfo(sceneId) != null)
        {
            return true;
        }

        try
        {
            var directory = _scenes.GetSceneDirectory(sceneId);
            return File.Exists(Path.Combine(directory, "scene.json"));
        }
        catch
        {
            return false;
        }
    }

    private static int FindPrimaryIndex(IReadOnlyList<DisplayMonitorInfo> monitors)
    {
        for (var i = 0; i < monitors.Count; i++)
        {
            if (monitors[i].IsPrimary)
            {
                return i;
            }
        }

        return -1;
    }

    private static int FindMatchingBindingIndex(
        DisplayMonitorInfo targetMonitor,
        IReadOnlyList<DisplayMonitorInfo> allMonitors,
        IReadOnlyList<MonitorSceneBinding> bindings)
    {
        var targetIndex = -1;
        for (var i = 0; i < allMonitors.Count; i++)
        {
            if (string.Equals(allMonitors[i].DeviceName, targetMonitor.DeviceName, StringComparison.OrdinalIgnoreCase))
            {
                targetIndex = i;
                break;
            }
        }

        IReadOnlyList<DisplayMonitorInfo> scope = targetIndex >= 0 ? allMonitors : new[] { targetMonitor };
        var scopeIndex = targetIndex >= 0 ? targetIndex : 0;
        var matches = MonitorIdentityMatcher.Match(scope, bindings, static b => b.Monitor);
        return matches.TryGetValue(scopeIndex, out var match) ? match.ItemIndex : -1;
    }

    private static bool ShouldHealIdentity(MonitorIdentity stored, MonitorIdentity live, MonitorMatchTier tier)
    {
        if (tier != MonitorMatchTier.ExactDevicePath)
        {
            return true;
        }

        if (string.IsNullOrEmpty(stored.EdidSerialNumber) && !string.IsNullOrEmpty(live.EdidSerialNumber))
        {
            return true;
        }

        if (string.IsNullOrEmpty(stored.FriendlyName) && !string.IsNullOrEmpty(live.FriendlyName))
        {
            return true;
        }

        return stored.LastKnownWidth != live.LastKnownWidth || stored.LastKnownHeight != live.LastKnownHeight;
    }

    private static void MergeIdentityInto(MonitorIdentity target, MonitorIdentity source)
    {
        if (!string.IsNullOrEmpty(source.DevicePath))
        {
            target.DevicePath = source.DevicePath;
        }

        if (source.HasEdidIds)
        {
            target.EdidManufacturerId = source.EdidManufacturerId;
            target.EdidProductCodeId = source.EdidProductCodeId;
        }

        if (!string.IsNullOrEmpty(source.EdidSerialNumber))
        {
            target.EdidSerialNumber = source.EdidSerialNumber;
        }

        if (!string.IsNullOrEmpty(source.FriendlyName))
        {
            target.FriendlyName = source.FriendlyName;
        }

        if (!string.IsNullOrEmpty(source.ConnectorSignature))
        {
            target.ConnectorSignature = source.ConnectorSignature;
        }

        if (!string.IsNullOrEmpty(source.FallbackDeviceName))
        {
            target.FallbackDeviceName = source.FallbackDeviceName;
        }

        if (source.LastKnownWidth > 0 && source.LastKnownHeight > 0)
        {
            target.LastKnownWidth = source.LastKnownWidth;
            target.LastKnownHeight = source.LastKnownHeight;
        }
    }
}

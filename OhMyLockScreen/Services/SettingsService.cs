using System;
using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Core.Helpers;
using OhMyLockScreen.Models;
using OhMyLockScreen.Shared.Models;

namespace OhMyLockScreen.Services;

public sealed class SettingsService(ILogger<SettingsService> logger, string settingsPath)
    : ObservableObject, IDisposable
{
    private readonly object _sync = new();
    private Settings _settings = new();
    private Exception? _readFailure;
    private bool _isLoaded;
    private bool _isDisposed;
    internal bool ReadOnly { get; init; }

    public Settings Settings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                if (ReferenceEquals(_settings, value)) return;
                _settings.PropertyChanged -= OnSettingsChanged;
                _settings = value;
                if (_isLoaded) _settings.PropertyChanged += OnSettingsChanged;
                OnPropertyChanged();
            }
        }
    }

    public Task LoadSettingsAsync()
    {
        ReloadSettings();
        return Task.CompletedTask;
    }

    public void ReloadSettings()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            _settings.PropertyChanged -= OnSettingsChanged;
            _isLoaded = false;
            try
            {
                if (ReadOnly)
                {
                    using var stream = File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    Settings = ConfigureFileHelper.LoadConfig<Settings>(stream);
                }
                else
                {
                    var loaded = ConfigureFileHelper.LoadConfig<Settings>(settingsPath, out var error);
                    // 文件被占用不代表内容已损坏，不能在解锁文件后用启动默认值或旧模型覆盖它。
                    if (error is IOException or UnauthorizedAccessException && File.Exists(settingsPath))
                    {
                        _readFailure = error;
                        return;
                    }

                    _readFailure = null;
                    Settings = loaded;
                }
            }
            finally
            {
                _isLoaded = true;
                _settings.PropertyChanged += OnSettingsChanged;
            }
        }
    }

    public void SaveSettings(string note = "")
    {
        if (ReadOnly) return;
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (_readFailure != null)
            {
                throw new IOException("上次读取应用设置失败，请在文件可用后重新加载设置。", _readFailure);
            }

            logger.LogInformation("写入应用设置：{Note}", note);
            ConfigureFileHelper.SaveConfig(settingsPath, _settings);
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ReadOnly) return;
        lock (_sync)
        {
            if (!_isLoaded || _isDisposed || _readFailure != null || !ReferenceEquals(sender, _settings)) return;
            try
            {
                SaveSettings(e.PropertyName ?? "");
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "自动保存应用设置失败");
            }
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_isDisposed) return;
            _settings.PropertyChanged -= OnSettingsChanged;
            _isDisposed = true;
        }
    }
}

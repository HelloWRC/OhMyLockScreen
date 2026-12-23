using System.ComponentModel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Models.Media;

namespace OhMyLockScreen.Services.Media;

public sealed class MediaStateService : IMediaStateService, IHostedService, IDisposable
{
    private readonly IMediaSessionSource _source;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MediaStateService> _logger;
    private readonly object _sync = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _stopping;
    private ITimer? _timer;
    private Task? _initializationTask;
    private MediaState _state = MediaState.Empty;
    private MediaState _placeholder = new()
    {
        HasSession = true,
        Title = "再会",
        Artist = "はるまきごはん",
        AlbumTitle = "ふたりの",
        AlbumArtist = "はるまきごはん",
        PlaybackType = "Music",
        SourceAppId = "媒体预览",
        Position = TimeSpan.FromSeconds(14),
        EndTime = TimeSpan.FromSeconds(239),
        MaxSeekTime = TimeSpan.FromSeconds(239),
        ThemeColor = 0xFF606060
    };
    private long _version;
    private bool _started;
    private volatile bool _stopped;

    public MediaStateService(IMediaSessionSource source, TimeProvider timeProvider, ILogger<MediaStateService> logger)
    {
        _source = source;
        _timeProvider = timeProvider;
        _logger = logger;
        _stopping = _lifetime.Token;
    }

    public MediaState State => Volatile.Read(ref _state);
    public MediaState Placeholder => Volatile.Read(ref _placeholder);

    public event PropertyChangedEventHandler? PropertyChanged;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        using var _ = StartupTelemetry.IsActive
            ? StartupTelemetry.BeginHostedServiceStart(nameof(MediaStateService))
            : default;
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        lock (_sync)
        {
            if (_stopped || _started)
            {
                return Task.CompletedTask;
            }

            _started = true;
            _source.Changed += OnSourceChanged;
            // 后台初始化系统媒体会话与占位封面，避免阻塞冷启动；完成前默认无播放媒体信息。
            _initializationTask = Task.Run(InitializeAsync, CancellationToken.None);
        }

        return Task.CompletedTask;
    }

    internal Task WaitForInitializationAsync() => _initializationTask ?? Task.CompletedTask;

    private async Task InitializeAsync()
    {
        var placeholderTask = LoadPlaceholderAsync();
        try
        {
            await _source.StartAsync(_stopping).ConfigureAwait(false);
            await RefreshAsync().ConfigureAwait(false);
            lock (_sync)
            {
                if (_stopped)
                {
                    return;
                }

                _timer = _timeProvider.CreateTimer(_ => AdvancePosition(), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法初始化系统媒体会话");
        }
        finally
        {
            await placeholderTask.ConfigureAwait(false);
        }
    }

    private async Task LoadPlaceholderAsync()
    {
        try
        {
            var artwork = await _source.ReadPlaceholderAsync(_stopping).ConfigureAwait(false);
            lock (_sync)
            {
                if (_stopped)
                {
                    return;
                }

                Volatile.Write(ref _placeholder, _placeholder with
                {
                    Cover = artwork.Cover,
                    CoverWidth = artwork.CoverWidth,
                    CoverHeight = artwork.CoverHeight,
                    ThemeColor = artwork.ThemeColor
                });
            }

            NotifyPropertyChanged(nameof(Placeholder));
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "无法加载媒体占位封面");
        }
    }

    private void OnSourceChanged(object? sender, EventArgs args) => _ = RefreshAsync();

    private void AdvancePosition()
    {
        lock (_sync)
        {
            var state = State;
            if (_stopped || !state.CanProjectPosition)
            {
                return;
            }

            var now = _timeProvider.GetUtcNow();
            Volatile.Write(ref _state, state with { Position = state.GetPosition(now), LastUpdatedTime = now });
        }

        NotifyStateChanged();
    }

    private async Task RefreshAsync()
    {
        long version;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            version = ++_version;
        }

        try
        {
            // WinRT callbacks may arrive on a UI thread; image decoding stays off that thread.
            var state = await Task.Run(() => _source.ReadAsync(_stopping), _stopping).ConfigureAwait(false);
            lock (_sync)
            {
                if (_stopped || version != _version)
                {
                    return;
                }

                Volatile.Write(ref _state, state);
            }

            NotifyStateChanged();
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "无法读取系统媒体状态");
            lock (_sync)
            {
                if (_stopped || version != _version)
                {
                    return;
                }

                Volatile.Write(ref _state, MediaState.Empty);
            }

            NotifyStateChanged();
        }
    }

    public Task<bool> ExecuteAsync(MediaAction action, CancellationToken cancellationToken = default)
    {
        var state = State;
        var enabled = action switch
        {
            MediaAction.Previous => state.CanPrevious,
            MediaAction.Next => state.CanNext,
            _ => state.CanPlayPause
        };
        return state.HasSession && enabled
            ? RunOperationAsync(token => _source.ExecuteAsync(action, token), cancellationToken)
            : Task.FromResult(false);
    }

    public Task<bool> SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        var state = State;
        if (!state.HasSession || !state.CanSeek || state.MaxSeekTime < state.MinSeekTime)
        {
            return Task.FromResult(false);
        }

        var target = TimeSpan.FromTicks(Math.Clamp(position.Ticks, state.MinSeekTime.Ticks, state.MaxSeekTime.Ticks));
        return RunOperationAsync(token => _source.SeekAsync(target, token), cancellationToken);
    }

    private async Task<bool> RunOperationAsync(Func<CancellationToken, Task<bool>> operation, CancellationToken cancellationToken)
    {
        if (_stopped)
        {
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping);
        try
        {
            return await operation(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "媒体控制请求失败");
            return false;
        }
        finally
        {
            await RefreshAsync().ConfigureAwait(false);
        }
    }

    private void NotifyStateChanged() => NotifyPropertyChanged(nameof(State));

    private void NotifyPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        ITimer? timer;
        lock (_sync)
        {
            if (_stopped)
            {
                return;
            }

            _stopped = true;
            ++_version;
            timer = _timer;
            _timer = null;
        }

        _source.Changed -= OnSourceChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
        timer?.Dispose();
        _source.Dispose();
    }
}

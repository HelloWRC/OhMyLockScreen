using System.ComponentModel;
using System.Reactive.Disposables;
using Microsoft.Extensions.DependencyInjection;
using OhMyLockScreen.Core.Abstractions.Services.Audio;
using OhMyLockScreen.Services.WebView;
using OhMyLockScreen.Shared.Abstractions.Services.Media;
using OhMyLockScreen.Shared.Abstractions.Services.Scripting;
using OhMyLockScreen.Shared.Abstractions.Services.SystemStatus;
using OhMyLockScreen.Shared.Extensions.Scripting;
using OhMyLockScreen.Shared.Models.SystemStatus;

namespace OhMyLockScreen.Services.Scripting.Drivers;

internal static class BuiltInJsDrivers
{
    public static IServiceCollection AddJsDrivers(this IServiceCollection services)
    {
        services.AddSingleton<JsDriverCatalog>();
        services.AddSingleton<JsDriverHost>();
        services.AddSingleton<IJsDriverHost>(provider => provider.GetRequiredService<JsDriverHost>());
        services.AddJsDriverConverter<NetworkInfo.JsConverter>();
        services.AddJsDriverConverter<MediaInfo.JsConverter>();
        services.AddJsDriverSource("useTime", p => new ClockSource(p.GetRequiredService<TimeProvider>()),
            "当前 Unix 毫秒时间戳，每秒更新一次。可传给 new Date()。");
        services.AddJsDriverSource("useMedia", p => new MediaSource(
            p.GetRequiredService<IMediaStateService>(), p.GetRequiredService<TimeProvider>()),
            "系统媒体会话。position 和 duration 以秒为单位。");
        services.AddJsDriverSource("useSpectrum", p => new SpectrumSource(
            p.GetRequiredService<IAudioSpectrumService>(), p.GetRequiredService<TimeProvider>()),
            "从低频到高频的 64 个线性幅值。");
        AddStatus("useVolume", SystemStatusKind.Volume, s => Math.Clamp(s.Percent / 100d, 0, 1), "系统音量，范围 0 到 1。");
        AddStatus("useMuted", SystemStatusKind.Volume, s => s.IsMuted, "是否静音。");
        AddStatus("useBattery", SystemStatusKind.Battery, s => Math.Clamp(s.Percent / 100d, 0, 1), "剩余电量，范围 0 到 1。");
        AddStatus("useCharging", SystemStatusKind.Battery, s => s.IsCharging, "电池是否正在充电。");
        AddStatus("useNetwork", SystemStatusKind.Network, s => new NetworkInfo
        {
            Connected = s.Availability == SystemStatusAvailability.Available,
            Name = s.NetworkName,
            Kind = s.NetworkKind,
            SignalBars = s.SignalBars
        }, "网络连接状态、名称、类型和信号格数。");
        return services;

        void AddStatus<T>(string name, SystemStatusKind kind, Func<SystemStatusSnapshot, T> select, string description) =>
            services.AddJsDriverSource(name, p => new StatusSource<T>(
                p.GetRequiredService<ISystemStatusService>(), kind, select), description);
    }

    private sealed class StatusSource<T>(ISystemStatusService service, SystemStatusKind kind,
        Func<SystemStatusSnapshot, T> select) : IJsDriverSource<T>
    {
        public T GetValue() => select(service.GetState(kind));

        public IDisposable Subscribe(Action invalidate)
        {
            var lease = service.Acquire(kind);
            var previous = service.GetState(kind);
            service.Changed += OnChanged;
            return Disposable.Create(() =>
            {
                service.Changed -= OnChanged;
                lease.Dispose();
            });

            void OnChanged(object? sender, SystemStatusChangedEventArgs args)
            {
                if (args.Kind != kind)
                {
                    return;
                }

                var snapshot = service.GetState(kind);
                var before = Interlocked.Exchange(ref previous, snapshot);
                if (!EqualityComparer<T>.Default.Equals(select(before), select(snapshot)))
                {
                    invalidate();
                }
            }
        }
    }

    private sealed class ClockSource(TimeProvider clock) : IJsDriverSource<long>
    {
        public long GetValue() => clock.GetUtcNow().ToUnixTimeMilliseconds();

        public IDisposable Subscribe(Action invalidate) => clock.CreateTimer(_ => invalidate(), null,
            TimeSpan.FromMilliseconds(1000 - clock.GetUtcNow().Millisecond), TimeSpan.FromSeconds(1));
    }

    private sealed class MediaSource(IMediaStateService service, TimeProvider clock) : IJsDriverSource<MediaInfo>
    {
        public MediaInfo GetValue()
        {
            var state = service.State;
            return new MediaInfo
            {
                HasSession = state.HasSession,
                IsPlaying = state.IsPlaying,
                Title = state.Title,
                Artist = state.Artist,
                Album = state.AlbumTitle,
                Position = (state.GetPosition(clock.GetUtcNow()) - state.StartTime).TotalSeconds,
                Duration = state.Duration.TotalSeconds
            };
        }

        public IDisposable Subscribe(Action invalidate)
        {
            service.PropertyChanged += OnChanged;
            return Disposable.Create(() => service.PropertyChanged -= OnChanged);

            void OnChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName is nameof(service.State) or null or "")
                {
                    invalidate();
                }
            }
        }
    }

    private sealed class SpectrumSource(IAudioSpectrumService service, TimeProvider clock) : IJsDriverSource<double[]>
    {
        private readonly WallpaperEngineAudioAdapter _adapter = new();
        private DateTimeOffset _lastRead;

        public double[] GetValue()
        {
            var now = clock.GetUtcNow();
            var snapshot = service.State;
            if (!snapshot.IsAvailable)
            {
                // 断连只通知一次，不能依赖后续帧让频谱衰减到零。
                _adapter.Reset();
            }

            var bands = _adapter.BuildBands(snapshot, now - _lastRead, now, mirror: false);
            _lastRead = now;
            return bands;
        }

        public IDisposable Subscribe(Action invalidate)
        {
            var lease = service.Acquire();
            service.Changed += OnChanged;
            return Disposable.Create(() =>
            {
                service.Changed -= OnChanged;
                lease.Dispose();
            });

            void OnChanged(object? sender, EventArgs args) => invalidate();
        }
    }
}

[JsDriverType]
internal partial record struct NetworkInfo
{
    public bool Connected
    {
        get; init;
    }
    public string Name
    {
        get; init;
    }
    public SystemNetworkKind Kind
    {
        get; init;
    }
    public byte? SignalBars
    {
        get; init;
    }
}

[JsDriverType]
internal partial struct MediaInfo
{
    public bool HasSession
    {
        get; init;
    }
    public bool IsPlaying
    {
        get; init;
    }
    public string Title
    {
        get; init;
    }
    public string Artist
    {
        get; init;
    }
    public string Album
    {
        get; init;
    }
    public double Position
    {
        get; init;
    }
    public double Duration
    {
        get; init;
    }
}

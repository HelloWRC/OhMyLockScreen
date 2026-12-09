using System.Text.Json;

namespace OhMyLockScreen.Services.WebView;

/// <summary>生成 Wallpaper Engine 网页壁纸运行时兼容垫片脚本。</summary>
public static class WallpaperEngineShimScriptBuilder
{
    public static string BuildInitScript(WallpaperEngineProjectInfo project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var serializedPropsJson = JsonSerializer.Serialize(
            string.IsNullOrWhiteSpace(project.DefaultPropertiesJson) ? "{}" : project.DefaultPropertiesJson);

        return $$"""
            (() => {
                try {
                    const defaultProperties = JSON.parse({{serializedPropsJson}});
                    const defaultGeneralProperties = { fps: 60 };
                    const appliedListeners = typeof WeakSet === 'function' ? new WeakSet() : null;
                    let currentListener = window.wallpaperPropertyListener;

                    const dispatchToListener = (listener) => {
                        if (!listener || typeof listener !== 'object') {
                            return;
                        }
                        if (appliedListeners) {
                            if (appliedListeners.has(listener)) {
                                return;
                            }
                            appliedListeners.add(listener);
                        }
                        try {
                            if (typeof listener.applyGeneralProperties === 'function') {
                                listener.applyGeneralProperties(defaultGeneralProperties);
                            }
                        } catch {}
                        try {
                            if (typeof listener.applyUserProperties === 'function') {
                                listener.applyUserProperties(defaultProperties);
                            }
                        } catch {}
                    };

                    const scheduleDispatch = (listener) => {
                        if (!listener || typeof listener !== 'object') {
                            return;
                        }
                        setTimeout(() => dispatchToListener(listener), 0);
                    };

                    if (typeof window.wallpaperRegisterAudioListener !== 'function') {
                        window.wallpaperRegisterAudioListener = function () {};
                    }

                    try {
                        Object.defineProperty(window, 'wallpaperPropertyListener', {
                            configurable: true,
                            enumerable: true,
                            get() {
                                return currentListener;
                            },
                            set(value) {
                                currentListener = value;
                                scheduleDispatch(value);
                            }
                        });
                    } catch {}

                    if (currentListener) {
                        scheduleDispatch(currentListener);
                    }

                    const onReady = () => dispatchToListener(window.wallpaperPropertyListener);
                    if (document.readyState === 'loading') {
                        document.addEventListener('DOMContentLoaded', onReady, { once: true });
                    }
                    window.addEventListener('load', onReady, { once: true });
                } catch {}
            })();
            """;
    }
}

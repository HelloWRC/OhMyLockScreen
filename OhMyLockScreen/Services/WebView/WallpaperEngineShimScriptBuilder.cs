using System.Text.Json;
using System.Text.Json.Nodes;
using OhMyLockScreen.Models.Scene;

namespace OhMyLockScreen.Services.WebView;

public sealed record WallpaperEngineRuntimeConfig(
    string? VirtualHost = null,
    WallpaperEngineLifecycleMode LifecycleMode = WallpaperEngineLifecycleMode.Screensaver,
    int FpsLimit = WebView2ComponentSettings.DefaultWallpaperEngineFpsLimit,
    string LanguageCode = WallpaperEngineLanguageMapper.FallbackLanguageCode,
    bool InitiallyPaused = false,
    string? EffectivePropertiesJson = null);

/// <summary>生成 Wallpaper Engine 网页壁纸运行时兼容垫片脚本与宿主机消息载荷。</summary>
public static class WallpaperEngineShimScriptBuilder
{
    public const string MessageTypeAudioListener = "omls.we.audioListener";
    public const string MessageTypeMediaListener = "omls.we.mediaListener";

    public const string HostEventGeneral = "omls.we.general";
    public const string HostEventUserProperties = "omls.we.userProperties";
    public const string HostEventPaused = "omls.we.paused";
    public const string HostEventAudio = "omls.we.audio";
    public const string HostEventMediaStatus = "omls.we.mediaStatus";
    public const string HostEventMediaProperties = "omls.we.mediaProperties";
    public const string HostEventMediaThumbnail = "omls.we.mediaThumbnail";
    public const string HostEventMediaPlayback = "omls.we.mediaPlayback";
    public const string HostEventMediaTimeline = "omls.we.mediaTimeline";

    public static string BuildInitScript(WallpaperEngineProjectInfo project) =>
        BuildInitScript(project, new WallpaperEngineRuntimeConfig());

    public static string BuildInitScript(WallpaperEngineProjectInfo project, WallpaperEngineRuntimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(config);

        var propsRaw = !string.IsNullOrWhiteSpace(config.EffectivePropertiesJson)
            ? config.EffectivePropertiesJson
            : string.IsNullOrWhiteSpace(project.DefaultPropertiesJson)
                ? "{}"
                : project.DefaultPropertiesJson;
        var serializedPropsJson = JsonSerializer.Serialize(propsRaw);
        var virtualOrigin = string.IsNullOrWhiteSpace(config.VirtualHost)
            ? string.Empty
            : $"https://{config.VirtualHost}";
        var serializedOrigin = JsonSerializer.Serialize(virtualOrigin);
        var serializedLanguage = JsonSerializer.Serialize(
            string.IsNullOrWhiteSpace(config.LanguageCode)
                ? WallpaperEngineLanguageMapper.FallbackLanguageCode
                : config.LanguageCode);
        var fps = WebView2ComponentSettings.NormalizeFpsLimit(config.FpsLimit);
        var isScreensaver = config.LifecycleMode == WallpaperEngineLifecycleMode.Screensaver ? "true" : "false";
        var initiallyPaused = config.InitiallyPaused ? "true" : "false";
        var blobPrefix = JsonSerializer.Serialize(WebView2ComponentSettings.VirtualBlobPrefix + "/");

        return $$"""
            (() => {
                try {
                    const expectedOrigin = {{serializedOrigin}};
                    if (expectedOrigin && window.location && window.location.origin !== expectedOrigin) {
                        return;
                    }

                    const isScreensaverMode = {{isScreensaver}};
                    const blobPrefix = {{blobPrefix}};
                    const currentGeneral = { fps: {{fps}}, language: {{serializedLanguage}} };
                    const currentUserProperties = JSON.parse({{serializedPropsJson}});
                    let currentPaused = {{initiallyPaused}};
                    let pageLoaded = false;

                    const postHostMessage = (payload) => {
                        try {
                            if (window.chrome && window.chrome.webview && typeof window.chrome.webview.postMessage === 'function') {
                                window.chrome.webview.postMessage(payload);
                            }
                        } catch {}
                    };

                    // 1. Utility functions (window.wallpaperGetUtilities)
                    const utilitiesApi = Object.freeze({
                        isScreensaver: function () { return isScreensaverMode; },
                        isWallpaper: function () { return !isScreensaverMode; }
                    });
                    window.wallpaperGetUtilities = function () {
                        return utilitiesApi;
                    };

                    // 2. Property & lifecycle listener (window.wallpaperPropertyListener)
                    const appliedGeneralFns = typeof WeakSet === 'function' ? new WeakSet() : null;
                    const appliedUserFns = typeof WeakSet === 'function' ? new WeakSet() : null;
                    const appliedInitialPauseFns = typeof WeakSet === 'function' ? new WeakSet() : null;
                    let currentListener = window.wallpaperPropertyListener;

                    const dispatchInitialToListener = (listener) => {
                        if (!listener || typeof listener !== 'object') {
                            return;
                        }
                        try {
                            if (typeof listener.applyGeneralProperties === 'function') {
                                if (!appliedGeneralFns || !appliedGeneralFns.has(listener.applyGeneralProperties)) {
                                    if (appliedGeneralFns) appliedGeneralFns.add(listener.applyGeneralProperties);
                                    listener.applyGeneralProperties(Object.assign({}, currentGeneral));
                                }
                            }
                        } catch {}
                        try {
                            if (typeof listener.applyUserProperties === 'function') {
                                if (!appliedUserFns || !appliedUserFns.has(listener.applyUserProperties)) {
                                    if (appliedUserFns) appliedUserFns.add(listener.applyUserProperties);
                                    listener.applyUserProperties(JSON.parse(JSON.stringify(currentUserProperties)));
                                }
                            }
                        } catch {}
                        try {
                            if (currentPaused && typeof listener.setPaused === 'function') {
                                if (!appliedInitialPauseFns || !appliedInitialPauseFns.has(listener.setPaused)) {
                                    if (appliedInitialPauseFns) appliedInitialPauseFns.add(listener.setPaused);
                                    listener.setPaused(true);
                                }
                            }
                        } catch {}
                    };

                    const scheduleInitialDispatch = (listener) => {
                        if (!pageLoaded || !listener || typeof listener !== 'object') {
                            return;
                        }
                        setTimeout(() => dispatchInitialToListener(window.wallpaperPropertyListener || listener), 0);
                    };

                    try {
                        Object.defineProperty(window, 'wallpaperPropertyListener', {
                            configurable: true,
                            enumerable: true,
                            get() {
                                return currentListener;
                            },
                            set(value) {
                                currentListener = value;
                                if (pageLoaded) {
                                    scheduleInitialDispatch(value);
                                }
                            }
                        });
                    } catch {}

                    // 3. Audio listener (window.wallpaperRegisterAudioListener)
                    let audioListener = null;
                    window.wallpaperRegisterAudioListener = function (callback) {
                        audioListener = typeof callback === 'function' ? callback : null;
                        postHostMessage({ type: '{{MessageTypeAudioListener}}', active: audioListener !== null });
                    };

                    // 4. Media integration API (window.wallpaperMediaIntegration + 5 register functions)
                    window.wallpaperMediaIntegration = Object.freeze({
                        PLAYBACK_STOPPED: {{WallpaperEngineMediaAdapter.PlaybackStopped}},
                        PLAYBACK_PLAYING: {{WallpaperEngineMediaAdapter.PlaybackPlaying}},
                        PLAYBACK_PAUSED: {{WallpaperEngineMediaAdapter.PlaybackPaused}}
                    });

                    const mediaListeners = {
                        status: null,
                        properties: null,
                        thumbnail: null,
                        playback: null,
                        timeline: null
                    };
                    const latestMediaEvents = {
                        status: { enabled: true },
                        properties: null,
                        thumbnail: null,
                        playback: null,
                        timeline: null
                    };

                    const dispatchMediaEvent = (kind, snapshot) => {
                        const fn = mediaListeners[kind];
                        if (!pageLoaded || typeof fn !== 'function' || snapshot === null) {
                            return;
                        }
                        if (kind === 'playback' && snapshot.state === window.wallpaperMediaIntegration.PLAYBACK_STOPPED && !deliveredInitialMedia.playback) {
                            return;
                        }
                        deliveredInitialMedia[kind] = true;
                        try { fn(Object.assign({}, snapshot)); } catch {}
                    };

                    const deliveredInitialMedia = {
                        status: false,
                        properties: false,
                        thumbnail: false,
                        playback: false,
                        timeline: false
                    };

                    const flushPendingMediaListeners = () => {
                        for (const kind of ['status', 'properties', 'thumbnail', 'playback', 'timeline']) {
                            if (typeof mediaListeners[kind] === 'function' && latestMediaEvents[kind] !== null && !deliveredInitialMedia[kind]) {
                                dispatchMediaEvent(kind, latestMediaEvents[kind]);
                            }
                        }
                    };

                    const registerMedia = (kind, callback) => {
                        const fn = typeof callback === 'function' ? callback : null;
                        mediaListeners[kind] = fn;
                        deliveredInitialMedia[kind] = false;
                        postHostMessage({ type: '{{MessageTypeMediaListener}}', kind, active: fn !== null });
                        if (pageLoaded && fn && latestMediaEvents[kind] !== null) {
                            const snapshot = latestMediaEvents[kind];
                            if (kind !== 'playback' || snapshot.state !== window.wallpaperMediaIntegration.PLAYBACK_STOPPED) {
                                setTimeout(() => {
                                    if (pageLoaded && mediaListeners[kind] === fn) {
                                        deliveredInitialMedia[kind] = true;
                                        try { fn(Object.assign({}, snapshot)); } catch {}
                                    }
                                }, 0);
                            }
                        }
                    };

                    window.wallpaperRegisterMediaStatusListener = (cb) => registerMedia('status', cb);
                    window.wallpaperRegisterMediaPropertiesListener = (cb) => registerMedia('properties', cb);
                    window.wallpaperRegisterMediaThumbnailListener = (cb) => registerMedia('thumbnail', cb);
                    window.wallpaperRegisterMediaPlaybackListener = (cb) => registerMedia('playback', cb);
                    window.wallpaperRegisterMediaTimelineListener = (cb) => registerMedia('timeline', cb);

                    // 5. Placeholders for unimplemented Wallpaper Engine APIs (directory ondemand, RGB / LED / iCUE)
                    window.wallpaperRequestRandomFileForProperty = function (propertyName, callback) {
                        if (typeof callback === 'function') {
                            setTimeout(() => {
                                try { callback(String(propertyName || ''), ''); } catch {}
                            }, 0);
                        }
                    };

                    if (typeof window.wallpaperPluginListener === 'undefined') {
                        window.wallpaperPluginListener = null;
                    }

                    if (!window.wpPlugins || typeof window.wpPlugins !== 'object') {
                        window.wpPlugins = {};
                    }
                    if (!window.wpPlugins.led) {
                        window.wpPlugins.led = {
                            setAllDevicesByImageData: function () {}
                        };
                    }

                    if (!window.cue) {
                        window.cue = {
                            getProtocolDetails: function (cb) {
                                if (typeof cb === 'function') {
                                    setTimeout(() => {
                                        try {
                                            cb({
                                                sdkVersion: '',
                                                serverVersion: '',
                                                sdkProtocolVersion: 0,
                                                serverProtocolVersion: 0,
                                                breakingChanges: false
                                            });
                                        } catch {}
                                    }, 0);
                                }
                            },
                            getDeviceCount: function (cb) {
                                if (typeof cb === 'function') {
                                    setTimeout(() => { try { cb(0); } catch {} }, 0);
                                }
                            },
                            getDeviceInfo: function (deviceIndex, cb) {
                                if (typeof cb === 'function') {
                                    setTimeout(() => { try { cb(null); } catch {} }, 0);
                                }
                            },
                            getLedPositionsByDeviceIndex: function (deviceIndex, cb) {
                                if (typeof cb === 'function') {
                                    setTimeout(() => { try { cb([]); } catch {} }, 0);
                                }
                            },
                            setLedsColorsAsync: function () {},
                            setAllLedsColorsAsync: function () {},
                            setLedColorsByImageData: function () {}
                        };
                    }

                    // 6. Transparent file:///__omls_blob__/ rewrite for user file properties stored as scene blobs
                    if (expectedOrigin) {
                        const blobUrlRegex = new RegExp('file:///+' + blobPrefix.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'), 'gi');
                        const rewriteBlobUrl = (value) => {
                            if (typeof value !== 'string' || value.indexOf(blobPrefix) === -1) {
                                return value;
                            }
                            return value.replace(blobUrlRegex, expectedOrigin + '/' + blobPrefix);
                        };

                        const patchSrcProperty = (proto) => {
                            try {
                                if (!proto) return;
                                const desc = Object.getOwnPropertyDescriptor(proto, 'src');
                                if (!desc || !desc.set || !desc.get) return;
                                Object.defineProperty(proto, 'src', {
                                    configurable: true,
                                    enumerable: desc.enumerable,
                                    get() { return desc.get.call(this); },
                                    set(v) { desc.set.call(this, rewriteBlobUrl(v)); }
                                });
                            } catch {}
                        };

                        patchSrcProperty(window.HTMLImageElement && window.HTMLImageElement.prototype);
                        patchSrcProperty(window.HTMLMediaElement && window.HTMLMediaElement.prototype);
                        patchSrcProperty(window.HTMLSourceElement && window.HTMLSourceElement.prototype);

                        try {
                            const origSetAttribute = Element.prototype.setAttribute;
                            Element.prototype.setAttribute = function (name, value) {
                                if (typeof name === 'string' && (name.toLowerCase() === 'src' || name.toLowerCase() === 'style' || name.toLowerCase() === 'href')) {
                                    value = rewriteBlobUrl(value);
                                }
                                return origSetAttribute.call(this, name, value);
                            };
                        } catch {}

                        try {
                            const styleProto = CSSStyleDeclaration && CSSStyleDeclaration.prototype;
                            if (styleProto) {
                                const origSetProperty = styleProto.setProperty;
                                styleProto.setProperty = function (prop, val, priority) {
                                    return origSetProperty.call(this, prop, rewriteBlobUrl(val), priority);
                                };
                                for (const cssProp of ['backgroundImage', 'background']) {
                                    const desc = Object.getOwnPropertyDescriptor(styleProto, cssProp);
                                    if (desc && desc.set && desc.get) {
                                        Object.defineProperty(styleProto, cssProp, {
                                            configurable: true,
                                            enumerable: desc.enumerable,
                                            get() { return desc.get.call(this); },
                                            set(v) { desc.set.call(this, rewriteBlobUrl(v)); }
                                        });
                                    }
                                }
                            }
                        } catch {}

                        try {
                            if (typeof window.fetch === 'function') {
                                const origFetch = window.fetch;
                                window.fetch = function (input, init) {
                                    if (typeof input === 'string') {
                                        input = rewriteBlobUrl(input);
                                    }
                                    return origFetch.call(this, input, init);
                                };
                            }
                        } catch {}

                        try {
                            const origXhrOpen = XMLHttpRequest && XMLHttpRequest.prototype && XMLHttpRequest.prototype.open;
                            if (origXhrOpen) {
                                XMLHttpRequest.prototype.open = function (method, url, ...rest) {
                                    return origXhrOpen.call(this, method, rewriteBlobUrl(url), ...rest);
                                };
                            }
                        } catch {}
                    }

                    // 7. Host -> Page message dispatcher
                    if (window.chrome && window.chrome.webview && typeof window.chrome.webview.addEventListener === 'function') {
                        window.chrome.webview.addEventListener('message', (event) => {
                            try {
                                const msg = event && event.data;
                                if (!msg || typeof msg !== 'object') {
                                    return;
                                }
                                const listener = window.wallpaperPropertyListener;
                                switch (msg.type) {
                                    case '{{HostEventGeneral}}':
                                        if (msg.properties && typeof msg.properties === 'object') {
                                            Object.assign(currentGeneral, msg.properties);
                                            if (pageLoaded && listener && typeof listener.applyGeneralProperties === 'function') {
                                                if (appliedGeneralFns) appliedGeneralFns.add(listener.applyGeneralProperties);
                                                listener.applyGeneralProperties(Object.assign({}, msg.properties));
                                            }
                                        }
                                        break;
                                    case '{{HostEventUserProperties}}':
                                        if (msg.properties && typeof msg.properties === 'object') {
                                            Object.assign(currentUserProperties, msg.properties);
                                            if (pageLoaded && listener && typeof listener.applyUserProperties === 'function') {
                                                if (appliedUserFns) appliedUserFns.add(listener.applyUserProperties);
                                                listener.applyUserProperties(JSON.parse(JSON.stringify(msg.properties)));
                                            }
                                        }
                                        break;
                                    case '{{HostEventPaused}}': {
                                        const nextPaused = !!msg.paused;
                                        if (nextPaused !== currentPaused) {
                                            currentPaused = nextPaused;
                                            if (pageLoaded && listener && typeof listener.setPaused === 'function') {
                                                if (appliedInitialPauseFns) appliedInitialPauseFns.add(listener.setPaused);
                                                listener.setPaused(currentPaused);
                                            }
                                        }
                                        break;
                                    }
                                    case '{{HostEventAudio}}':
                                        if (pageLoaded && !currentPaused && typeof audioListener === 'function' && Array.isArray(msg.data)) {
                                            audioListener(msg.data);
                                        }
                                        break;
                                    case '{{HostEventMediaStatus}}':
                                        latestMediaEvents.status = msg.data;
                                        if (pageLoaded && typeof mediaListeners.status === 'function') {
                                            deliveredInitialMedia.status = true;
                                            mediaListeners.status(Object.assign({}, msg.data));
                                        }
                                        break;
                                    case '{{HostEventMediaProperties}}':
                                        latestMediaEvents.properties = msg.data;
                                        if (pageLoaded && typeof mediaListeners.properties === 'function') {
                                            deliveredInitialMedia.properties = true;
                                            mediaListeners.properties(Object.assign({}, msg.data));
                                        }
                                        break;
                                    case '{{HostEventMediaThumbnail}}':
                                        latestMediaEvents.thumbnail = msg.data;
                                        if (pageLoaded && typeof mediaListeners.thumbnail === 'function') {
                                            deliveredInitialMedia.thumbnail = true;
                                            mediaListeners.thumbnail(Object.assign({}, msg.data));
                                        }
                                        break;
                                    case '{{HostEventMediaPlayback}}':
                                        latestMediaEvents.playback = msg.data;
                                        if (pageLoaded && typeof mediaListeners.playback === 'function') {
                                            deliveredInitialMedia.playback = true;
                                            mediaListeners.playback(Object.assign({}, msg.data));
                                        }
                                        break;
                                    case '{{HostEventMediaTimeline}}':
                                        latestMediaEvents.timeline = msg.data;
                                        if (pageLoaded && typeof mediaListeners.timeline === 'function') {
                                            deliveredInitialMedia.timeline = true;
                                            mediaListeners.timeline(Object.assign({}, msg.data));
                                        }
                                        break;
                                }
                            } catch {}
                        });
                    }

                    const finishPageLoad = () => {
                        if (pageLoaded) {
                            return;
                        }
                        pageLoaded = true;
                        dispatchInitialToListener(window.wallpaperPropertyListener);
                        flushPendingMediaListeners();
                    };

                    // 对齐 Wallpaper Engine（CEF OnLoadEnd）：延后到 window.load 及页面自身 onload/load 监听执行完毕后再派发初始事件与音视频回调。
                    const scheduleFinishPageLoad = () => {
                        setTimeout(finishPageLoad, 0);
                    };

                    if (document.readyState === 'complete') {
                        scheduleFinishPageLoad();
                    } else {
                        window.addEventListener('load', scheduleFinishPageLoad, { once: true });
                    }
                } catch {}
            })();
            """;
    }

    public static string BuildGeneralMessage(int? fps, string? language)
    {
        var props = new JsonObject();
        if (fps.HasValue)
        {
            props["fps"] = WebView2ComponentSettings.NormalizeFpsLimit(fps.Value);
        }

        if (!string.IsNullOrWhiteSpace(language))
        {
            props["language"] = language;
        }

        var root = new JsonObject
        {
            ["type"] = HostEventGeneral,
            ["properties"] = props
        };
        return root.ToJsonString();
    }

    public static string BuildUserPropertiesMessage(string propertiesJson)
    {
        var parsed = string.IsNullOrWhiteSpace(propertiesJson)
            ? new JsonObject()
            : JsonNode.Parse(propertiesJson) ?? new JsonObject();
        var root = new JsonObject
        {
            ["type"] = HostEventUserProperties,
            ["properties"] = parsed
        };
        return root.ToJsonString();
    }

    public static string BuildPausedMessage(bool paused)
    {
        var root = new JsonObject
        {
            ["type"] = HostEventPaused,
            ["paused"] = paused
        };
        return root.ToJsonString();
    }

    public static string BuildAudioMessage(double[] audioArray)
    {
        ArgumentNullException.ThrowIfNull(audioArray);
        var data = new JsonArray();
        for (var i = 0; i < audioArray.Length; i++)
        {
            data.Add(audioArray[i]);
        }

        var root = new JsonObject
        {
            ["type"] = HostEventAudio,
            ["data"] = data
        };
        return root.ToJsonString();
    }

    public static string BuildMediaMessage<TPayload>(string eventType, TPayload payload)
    {
        var root = new JsonObject
        {
            ["type"] = eventType,
            ["data"] = JsonSerializer.SerializeToNode(payload)
        };
        return root.ToJsonString();
    }
}

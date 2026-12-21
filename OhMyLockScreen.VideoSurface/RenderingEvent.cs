using WinRT;

namespace OhMyLockScreen.VideoSurface;

// CsWinRT 会合并 CompositionTarget.Rendering 的托管订阅，导致其他视图也在首个视图的线程上呈现。
// 直接在控件所属 UI 线程注册和撤销原生事件，让每个控件持有独立的令牌。
internal static unsafe class RenderingEvent
{
    private static readonly Guid CompositionTargetStatics = new("2B1AF03D-1ED2-4B59-BD00-7594EE92832B");

    private static IObjectReference GetTarget() =>
        ActivationFactory.Get("Windows.UI.Xaml.Media.CompositionTarget", CompositionTargetStatics);

    internal static EventRegistrationToken Subscribe(EventHandler<object> handler)
    {
        using var target = GetTarget();
        using var callback = ABI.System.EventHandler<object>.CreateMarshaler(handler);
        var pointer = target.ThisPtr;
        var addRendering = (delegate* unmanaged[Stdcall]<nint, nint, EventRegistrationToken*, int>)(*(nint**)pointer)[6];
        EventRegistrationToken token;
        ExceptionHelpers.ThrowExceptionForHR(addRendering(pointer, callback.ThisPtr, &token));
        return token;
    }

    internal static void Unsubscribe(EventRegistrationToken token)
    {
        using var target = GetTarget();
        var pointer = target.ThisPtr;
        var removeRendering = (delegate* unmanaged[Stdcall]<nint, EventRegistrationToken, int>)(*(nint**)pointer)[7];
        ExceptionHelpers.ThrowExceptionForHR(removeRendering(pointer, token));
    }
}

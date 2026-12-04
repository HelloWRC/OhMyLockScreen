using OhMyLockScreen;
using OhMyLockScreen.Helpers.UI;
using OhMyLockScreen.Shared.Controls.Scene;
using OhMyLockScreen.Views;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

internal static class WebView2SecurityTests
{
    internal static void Run(Action<string, Action> run)
    {
        run("WebView2SecurityState shows Frame 32 warning once per origin and re-shows on origin change", () =>
        {
            var state = new WebView2SecurityState();
            state.UpdateAddress(new Uri("https://www.example.com/login"));
            Check(state.CurrentHost == "www.example.com", "Expected host without default port.");
            Check(!state.IsInteractionWarningVisible, "Warning should stay hidden before pointer enters.");

            Check(state.OnPointerEnteredOrPressed(), "First pointer enter should trigger warning.");
            Check(state.IsInteractionWarningVisible, "Warning should be visible after pointer enter.");

            Check(state.AcknowledgeInteractionWarning(), "Clicking OK should dismiss warning.");
            Check(!state.IsInteractionWarningVisible, "Warning should be hidden after acknowledgment.");
            Check(state.IsCurrentOriginAcknowledged, "Current origin should be marked acknowledged.");

            state.OnPointerExited();
            Check(!state.OnPointerEnteredOrPressed(), "Re-entering same origin in same session should not re-trigger warning.");
            Check(!state.IsInteractionWarningVisible, "Warning should remain hidden for acknowledged origin.");

            // 同源路径变化不应重新触发警告。
            state.UpdateAddress(new Uri("https://www.example.com/account"));
            Check(!state.OnPointerEnteredOrPressed(), "Same-origin navigation should stay acknowledged.");

            // 跨域名跳转应重新触发警告。
            state.UpdateAddress(new Uri("https://other.example.org:8443/sign-in"));
            Check(state.CurrentHost == "other.example.org:8443", "Non-default port should be displayed in host.");
            Check(state.IsInteractionWarningVisible, "Pointer already inside should immediately show warning for new origin.");
            Check(state.AcknowledgeInteractionWarning(), "Acknowledging second origin should dismiss warning.");

            // 重置会话（如重新锁屏）后应恢复首次警告。
            state.Reset();
            state.UpdateAddress(new Uri("https://www.example.com/"));
            Check(state.OnPointerEnteredOrPressed(), "Resetting session should require acknowledging origin again.");
        });

        run("WebView2SecurityState manages Frame 33 input warning banner on DOM input, keyboard input, and dismissal", () =>
        {
            var state = new WebView2SecurityState();
            state.UpdateAddress(new Uri("https://www.example.com/"));

            Check(state.OnInputStateChanged(true), "Entering DOM input should show banner.");
            Check(state.IsInputWarningVisible, "Input banner should be visible.");

            // 手动关闭后，当前同一输入周期内不重复弹出。
            Check(state.DismissInputWarning(), "Dismissing banner should hide it.");
            Check(!state.IsInputWarningVisible, "Banner should stay hidden after dismiss.");
            Check(!state.OnInputStateChanged(true), "Polling while still in same input should not re-open dismissed banner.");

            // 收到键盘输入时即使之前关闭过也应重新显示。
            Check(state.OnKeyboardInputReceived(), "Keyboard input should re-show input banner.");
            Check(state.IsInputWarningVisible, "Input banner should be visible after keyboard input.");

            // 再次关闭，退出输入后重新进入输入应再次显示。
            Check(state.DismissInputWarning(), "Dismissing banner should hide it again.");
            Check(!state.OnInputStateChanged(false), "Leaving DOM input when already hidden should keep it hidden.");
            Check(state.OnInputStateChanged(true), "Re-entering DOM input should re-show banner.");
            Check(state.IsInputWarningVisible, "Banner should be visible on re-entry.");

            // 离开 DOM 输入应自动隐藏。
            Check(state.OnInputStateChanged(false), "Blurring DOM input should hide banner.");
            Check(!state.IsInputWarningVisible, "Banner should hide when leaving DOM input.");

            // 无 DOM 输入框（如 canvas）上收到键盘输入时，DOM 轮询 false 不应立即清掉横幅，直到失焦或关闭。
            Check(state.OnKeyboardInputReceived(), "Keyboard input outside DOM input should show banner.");
            Check(!state.OnInputStateChanged(false), "DOM poll reporting false should not hide keyboard-triggered banner.");
            Check(state.IsInputWarningVisible, "Keyboard-triggered banner should remain visible while focused.");
            Check(state.OnFocusLost(), "Losing WebView2 focus should hide keyboard-triggered banner.");
            Check(!state.IsInputWarningVisible, "Banner should hide on focus loss.");
        });

        run("WebView2SecurityOverlayLayout clamps address bar, banner, and warning card within viewport bounds", () =>
        {
            // 0. 顶部空间充足时，地址栏应紧贴网页上方且不遮挡网页内容。
            var centeredWithRoomAbove = WebView2SecurityOverlayLayout.Compute(
                viewportWidth: 1280,
                viewportHeight: 720,
                webBounds: new SecurityRect(320, 180, 640, 360),
                addressBarHeight: 36,
                isInputWarningVisible: false,
                inputBannerHeight: 0,
                warningCardDesiredWidth: 580,
                warningCardDesiredHeight: 230);

            Check(centeredWithRoomAbove.IsVisible, "Centered WebView2 should show overlay.");
            Check(centeredWithRoomAbove.AddressBarBounds.Top == 144 && centeredWithRoomAbove.AddressBarBounds.Bottom == 180,
                "Address bar should sit directly above WebView2 without occluding content when space allows.");
            Check(centeredWithRoomAbove.AddressBarBounds.Left == 320 && centeredWithRoomAbove.AddressBarBounds.Width == 640,
                "Address bar should align horizontally with WebView2.");

            // 1. WebView2 顶部和左侧超出屏幕外。
            var offscreenTopLeft = WebView2SecurityOverlayLayout.Compute(
                viewportWidth: 1280,
                viewportHeight: 720,
                webBounds: new SecurityRect(-120, -80, 600, 400),
                addressBarHeight: 36,
                isInputWarningVisible: true,
                inputBannerHeight: 50,
                warningCardDesiredWidth: 580,
                warningCardDesiredHeight: 230);

            Check(offscreenTopLeft.IsVisible, "Partially visible WebView2 should show overlay.");
            Check(offscreenTopLeft.AddressBarBounds.Left >= 0 && offscreenTopLeft.AddressBarBounds.Top >= 0,
                "Address bar must be clamped inside viewport top-left.");
            Check(offscreenTopLeft.AddressBarBounds.Right <= 1280 && offscreenTopLeft.AddressBarBounds.Bottom <= 720,
                "Address bar must stay within viewport bottom-right.");
            Check(offscreenTopLeft.InputBannerBounds.Top == offscreenTopLeft.AddressBarBounds.Bottom,
                "Input banner should sit directly below address bar.");
            Check(offscreenTopLeft.WarningCardBounds.Left >= 0 && offscreenTopLeft.WarningCardBounds.Top >= 0
                && offscreenTopLeft.WarningCardBounds.Right <= 1280 && offscreenTopLeft.WarningCardBounds.Bottom <= 720,
                "Warning card must remain completely inside viewport.");

            // 2. WebView2 尺寸极小且紧贴右下角。
            var tinyBottomRight = WebView2SecurityOverlayLayout.Compute(
                viewportWidth: 1280,
                viewportHeight: 720,
                webBounds: new SecurityRect(1200, 680, 120, 80),
                addressBarHeight: 36,
                isInputWarningVisible: true,
                inputBannerHeight: 50,
                warningCardDesiredWidth: 580,
                warningCardDesiredHeight: 230);

            Check(tinyBottomRight.IsVisible, "Small corner WebView2 should still show overlay.");
            Check(tinyBottomRight.AddressBarBounds.Width >= WebView2SecurityOverlayLayout.MinAddressBarWidth,
                "Address bar should keep minimum readable width.");
            Check(tinyBottomRight.AddressBarBounds.Right <= 1280 && tinyBottomRight.AddressBarBounds.Bottom <= 720,
                "Address bar should clamp left/up to stay inside viewport.");
            Check(tinyBottomRight.InputBannerBounds.Left >= 0 && tinyBottomRight.InputBannerBounds.Right <= 1280
                && tinyBottomRight.InputBannerBounds.Bottom <= 720,
                "Input banner should clamp inside viewport.");
            Check(tinyBottomRight.WarningCardBounds.Left >= 0 && tinyBottomRight.WarningCardBounds.Top >= 0
                && tinyBottomRight.WarningCardBounds.Right <= 1280 && tinyBottomRight.WarningCardBounds.Bottom <= 720,
                "Warning card should stay completely visible even for tiny corner WebView2.");

            // 3. WebView2 完全位于屏幕外。
            var completelyOffscreen = WebView2SecurityOverlayLayout.Compute(
                viewportWidth: 1280,
                viewportHeight: 720,
                webBounds: new SecurityRect(1400, 800, 400, 300),
                addressBarHeight: 36,
                isInputWarningVisible: false,
                inputBannerHeight: 0,
                warningCardDesiredWidth: 580,
                warningCardDesiredHeight: 230);

            Check(!completelyOffscreen.IsVisible, "Completely off-screen WebView2 should hide overlay.");
        });

        run("ScenePresenter.RequestDismissal triggers MainPage and ScenePreviewPage dismissal", () =>
        {
            var mainPage = new MainPage(null);
            Window.Current.Content = mainPage;
            mainPage.Load();
            var dismissalStarted = false;
            mainPage.RootScenePresenter.DismissalStarted += (_, _) => dismissalStarted = true;

            mainPage.RootScenePresenter.RequestDismissal();
            Check(mainPage.IsDismissalStarted && dismissalStarted && mainPage.RootScenePresenter.IsDismissing,
                "MainPage should start lock screen dismissal when ScenePresenter requests dismissal.");

            var frame = new Frame();
            var previewPage = new ScenePreviewPage();
            frame.Content = previewPage;
            Window.Current.Content = frame;
            previewPage.Load();
            var previewDismissalStarted = false;
            previewPage.RootScenePresenter.DismissalStarted += (_, _) => previewDismissalStarted = true;

            previewPage.RootScenePresenter.RequestDismissal();
            Check(previewDismissalStarted && previewPage.RootScenePresenter.IsDismissing,
                "ScenePreviewPage should start preview dismissal when ScenePresenter requests dismissal.");
        });
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

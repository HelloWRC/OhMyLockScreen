#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#undef GetCurrentTime
#include <windows.ui.xaml.hosting.desktopwindowxamlsource.h>
#include <appmodel.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Markup.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <fstream>

using namespace winrt;
using namespace Windows::UI::Xaml;

static void Trace(const char* format, ...)
{
    char buffer[1024];
    va_list args;
    va_start(args, format);
    int size = vsprintf_s(buffer, format, args);
    va_end(args);
    if (size > 0)
    {
        DWORD written;
        WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), buffer, size, &written, nullptr);
    }
}

static void PumpFor(DWORD milliseconds)
{
    const auto end = GetTickCount64() + milliseconds;
    while (GetTickCount64() < end)
    {
        MSG message;
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            if (message.message == WM_KEYDOWN || message.message == WM_LBUTTONDOWN ||
                message.message == WM_QUIT) throw hresult_canceled();
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
        Sleep(5);
    }
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int)
{
    const char* step = "identity";
    try
    {
        DWORD isolated = 0, bytes = 0;
        check_bool(GetTokenInformation(GetCurrentProcessToken(), TokenIsAppContainer,
                                       &isolated, sizeof(isolated), &bytes));
        wchar_t package[PACKAGE_FULL_NAME_MAX_LENGTH]{};
        UINT32 length = ARRAYSIZE(package);
        check_win32(GetCurrentPackageFullName(&length, package));
        wchar_t desktop[128]{};
        GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), UOI_NAME,
                                  desktop, sizeof(desktop), &bytes);
        Trace("child pid=%lu AppContainer=%lu desktop=%ls package=%ls\n",
              GetCurrentProcessId(), isolated, desktop, package);
        if (!isolated) return 2;

        step = "STA";
        init_apartment(apartment_type::single_threaded);
        step = "WindowsXamlManager";
        auto manager = Hosting::WindowsXamlManager::InitializeForCurrentThread();
        step = "CreateWindowEx";
        const int width = GetSystemMetrics(SM_CXSCREEN);
        const int height = GetSystemMetrics(SM_CYSCREEN);
        WNDCLASSW cls{};
        cls.lpfnWndProc = DefWindowProcW;
        cls.hInstance = instance;
        cls.hbrBackground = static_cast<HBRUSH>(GetStockObject(BLACK_BRUSH));
        cls.lpszClassName = L"OmlsSaverIslandB338";
        check_bool(RegisterClassW(&cls));
        HWND window = CreateWindowExW(WS_EX_TOPMOST | WS_EX_TOOLWINDOW, cls.lpszClassName,
            L"OMLS XAML probe", WS_POPUP | WS_CLIPCHILDREN, 0, 0, width, height,
            nullptr, nullptr, instance, nullptr);
        check_pointer(window);
        step = "DesktopWindowXamlSource";
        Hosting::DesktopWindowXamlSource source;
        auto native = source.as<IDesktopWindowXamlSourceNative>();
        step = "AttachToWindow";
        check_hresult(native->AttachToWindow(window));
        HWND island{};
        check_hresult(native->get_WindowHandle(&island));
        check_bool(SetWindowPos(island, nullptr, 0, 0, width, height, SWP_SHOWWINDOW | SWP_NOZORDER));
        step = "XamlReader";
        std::ifstream input("Island.xaml");
        std::string markup(std::istreambuf_iterator<char>{input}, {});
        auto root = Markup::XamlReader::Load(to_hstring(markup)).as<FrameworkElement>();
        auto left = root.FindName(L"LeftPanel").as<Controls::Border>();
        auto right = root.FindName(L"RightPanel").as<Controls::Border>();
        step = "Content";
        source.Content(root);
        ShowWindow(window, SW_SHOW);
        UpdateWindow(window);
        PumpFor(1700);
        Trace("attached=1 loaded=%d visible=%d size=%.1fx%.1f scale=%.2f\n",
              root.IsLoaded(), IsWindowVisible(island), root.ActualWidth(), root.ActualHeight(),
              root.XamlRoot().RasterizationScale());
        step = "swap";
        auto brush = left.Background();
        left.Background(right.Background());
        right.Background(brush);
        PumpFor(1400);
        step = "close";
        source.Content(nullptr);
        source.Close();
        DestroyWindow(window);
        manager.Close();
        Trace("closed\n");
        return 0;
    }
    catch (...)
    {
        Trace("failed step=%s hr=0x%08X\n", step, static_cast<unsigned>(to_hresult()));
        return 1;
    }
}

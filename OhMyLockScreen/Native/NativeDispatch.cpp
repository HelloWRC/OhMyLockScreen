#include <windows.h>
#undef GetCurrentTime
#include <roerrorapi.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Markup.h>
#include <algorithm>

namespace
{
    // A view can report an exception concurrently with another UI thread.
    struct DispatchStack
    {
        void* identity;
        void* frames[64];
        USHORT count;
    };
    thread_local DispatchStack current{};
}

extern "C" __declspec(dllexport) HRESULT StartDispatch() noexcept
{
    try
    {
        // Application owns the handler for its lifetime. Never hold a strong reference to the event.
        winrt::Windows::UI::Xaml::Application::Current().UnhandledException(
            [](auto const&, auto const& args) noexcept
            {
                current.count = RtlCaptureStackBackTrace(1, ARRAYSIZE(current.frames), current.frames, nullptr);
                current.identity = winrt::get_abi(args);
            });
        return S_OK;
    }
    catch (...)
    {
        return winrt::to_hresult();
    }
}

extern "C" __declspec(dllexport) UINT TakeDispatch(void* args, void** buffer, UINT capacity) noexcept
{
    const UINT size = current.identity == args ? (std::min<UINT>)(current.count, capacity) : 0;
    std::copy_n(current.frames, size, buffer);
    current = {};
    return size;
}

extern "C" __declspec(dllexport) HRESULT ReportDebugError(BOOL parseXaml) noexcept
{
    // Report the original WinRT error without throwing it through a managed catch site.
    if (parseXaml)
    {
        try
        {
            winrt::Windows::UI::Xaml::Markup::XamlReader::Load(L"<Grid");
            return E_UNEXPECTED;
        }
        catch (...)
        {
            winrt::to_hresult();
        }
    }
    else if (!RoOriginateErrorW(MAKE_HRESULT(SEVERITY_ERROR, FACILITY_ITF, 0x201), 0, L"OMLS WinRT stack test"))
    {
        return E_FAIL;
    }

    winrt::com_ptr<IRestrictedErrorInfo> error;
    HRESULT hr = GetRestrictedErrorInfo(error.put());
    if (FAILED(hr) || !error)
        return E_FAIL;
    hr = RoReportUnhandledError(error.get());
    // Otherwise the next XAML failure can be projected as this test exception.
    RoClearError();
    return hr;
}

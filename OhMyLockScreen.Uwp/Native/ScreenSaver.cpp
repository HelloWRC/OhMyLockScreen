#include <windows.h>
#include <string>
#include <string_view>

static DWORD WaitForSaver(HANDLE process)
{
    // 控制面板会等待 .scr 的消息队列空闲，再显示嵌入式预览。
    for (;;)
    {
        MSG message{};
        while (PeekMessageW(&message, nullptr, 0, 0, PM_REMOVE))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }

        const auto result = MsgWaitForMultipleObjects(1, &process, FALSE, INFINITE, QS_ALLINPUT);
        if (result == WAIT_OBJECT_0)
        {
            DWORD exitCode{};
            return GetExitCodeProcess(process, &exitCode) ? exitCode : GetLastError();
        }
        if (result == WAIT_FAILED) return GetLastError();
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR commandLine, int)
{
    const std::wstring_view arguments(commandLine);
    if (!arguments.empty() &&
        (arguments.size() < 2 || (arguments.front() != L'/' && arguments.front() != L'-') ||
         std::wstring_view(L"sSpPcC").find(arguments[1]) == std::wstring_view::npos))
    {
        return ERROR_INVALID_PARAMETER;
    }

    const auto size = GetEnvironmentVariableW(L"LOCALAPPDATA", nullptr, 0);
    if (!size) return ERROR_PATH_NOT_FOUND;
    std::wstring path(size, L'\0');
    const auto length = GetEnvironmentVariableW(L"LOCALAPPDATA", path.data(), size);
    if (!length || length >= size) return ERROR_PATH_NOT_FOUND;
    path.resize(length);
    path += L"\\Microsoft\\WindowsApps\\omls-screensaver.exe";

    std::wstring command = L"\"" + path + L"\" ";
    command.append(arguments);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
                        nullptr, nullptr, &startup, &child))
    {
        return GetLastError();
    }
    CloseHandle(child.hThread);

    const auto exitCode = WaitForSaver(child.hProcess);
    CloseHandle(child.hProcess);
    return static_cast<int>(exitCode);
}

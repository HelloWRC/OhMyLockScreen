#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <appmodel.h>
#include <tlhelp32.h>
#include <cstdio>
#include <filesystem>
#include <userenv.h>
#include <bcrypt.h>
#include <vector>

static std::filesystem::path AliasPath()
{
    wchar_t local[MAX_PATH]{};
    if (!GetEnvironmentVariableW(L"LOCALAPPDATA", local, MAX_PATH)) return {};
    return std::filesystem::path(local) / L"Microsoft\\WindowsApps\\omls-saverprobe-b338.exe";
}

static int StageSettings()
{
    auto alias = AliasPath();
    if (alias.empty()) return 1;
    const wchar_t* desktop = L"Control Panel\\Desktop";
    if (RegGetValueW(HKEY_CURRENT_USER, desktop, L"SCRNSAVE.EXE", RRF_RT_ANY,
                     nullptr, nullptr, nullptr) != ERROR_FILE_NOT_FOUND) return 2;
    auto set = [](const wchar_t* key, const wchar_t* name, const wchar_t* data)
    {
        DWORD size = static_cast<DWORD>((wcslen(data) + 1) * sizeof(wchar_t));
        auto status = RegSetKeyValueW(HKEY_CURRENT_USER, key, name, REG_SZ, data, size);
        if (status != ERROR_SUCCESS) return false;
        wchar_t actual[MAX_PATH]{};
        size = sizeof(actual);
        return RegGetValueW(HKEY_CURRENT_USER, key, name, RRF_RT_REG_SZ,
                            nullptr, actual, &size) == ERROR_SUCCESS && wcscmp(data, actual) == 0;
    };
    if (!set(L"Software\\OmlsSaverProbeB338", L"Control", L"B338")) return 3;
    if (!set(desktop, L"ScreenSaveActive", L"0")) return 4;
    if (!set(desktop, L"ScreenSaveTimeOut", L"10")) return 5;
    if (!set(desktop, L"SCRNSAVE.EXE", alias.c_str())) return 6;
    return 0;
}

static int ActivateSettings()
{
    wchar_t current[MAX_PATH]{};
    DWORD size = sizeof(current);
    if (RegGetValueW(HKEY_CURRENT_USER, L"Control Panel\\Desktop", L"SCRNSAVE.EXE",
                     RRF_RT_REG_SZ, nullptr, current, &size) != ERROR_SUCCESS ||
        !current[0] || AliasPath() != current) return 7;
    constexpr auto flags = SPIF_UPDATEINIFILE | SPIF_SENDCHANGE;
    if (!SystemParametersInfoW(SPI_SETSCREENSAVETIMEOUT, 10, nullptr, flags)) return 8;
    if (!SystemParametersInfoW(SPI_SETSCREENSAVEACTIVE, TRUE, nullptr, flags)) return 9;
    return 0;
}

static PSID PackageSid()
{
    wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH]{};
    UINT32 size = ARRAYSIZE(family);
    if (GetCurrentPackageFamilyName(&size, family) != ERROR_SUCCESS) return nullptr;
    PSID sid{};
    if (FAILED(DeriveAppContainerSidFromAppContainerName(family, &sid))) return nullptr;
    if (sid) return sid;

    // Match FutariNo's fallback for packaged processes returning S_OK with no SID.
    _wcslwr_s(family);
    DWORD hash[8]{};
    if (BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, reinterpret_cast<PUCHAR>(family),
                   (size - 1) * sizeof(wchar_t), reinterpret_cast<PUCHAR>(hash), sizeof(hash)) < 0)
        return nullptr;
    SID_IDENTIFIER_AUTHORITY authority = SECURITY_APP_PACKAGE_AUTHORITY;
    if (!AllocateAndInitializeSid(&authority, 8, SECURITY_APP_PACKAGE_BASE_RID,
            hash[0], hash[1], hash[2], hash[3], hash[4], hash[5], hash[6], &sid)) return nullptr;
    return sid;
}

static bool SampleIsland(DWORD child, bool swapped)
{
    auto hwnd = FindWindowW(L"OmlsSaverIslandB338", nullptr);
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    RECT bounds{};
    if (pid != child || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, &bounds)) return false;
    const int y = bounds.top + (bounds.bottom - bounds.top) / 4;
    const int quarter = (bounds.right - bounds.left) / 4;
    auto dc = GetDC(nullptr);
    auto left = GetPixel(dc, bounds.left + quarter, y);
    auto right = GetPixel(dc, bounds.right - quarter, y);
    ReleaseDC(nullptr, dc);
    constexpr auto blue = RGB(0x16, 0x46, 0x5E);
    constexpr auto purple = RGB(0x53, 0x32, 0x62);
    return left == (swapped ? purple : blue) && right == (swapped ? blue : purple);
}

static int StartIsland(const wchar_t* args)
{
    wchar_t path[MAX_PATH]{};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    auto layout = std::filesystem::path(path).parent_path();
    auto executable = layout / L"Island.exe";
    auto output = layout.parent_path() / L"island.log";
    SECURITY_ATTRIBUTES security{sizeof(security), nullptr, TRUE};
    auto file = CreateFileW(output.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                            &security, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return 10;
    SECURITY_CAPABILITIES caps{};
    caps.AppContainerSid = PackageSid();
    if (!caps.AppContainerSid) return 11;
    SIZE_T bytes = 0;
    InitializeProcThreadAttributeList(nullptr, 1, 0, &bytes);
    std::vector<BYTE> storage(bytes);
    STARTUPINFOEXW info{};
    info.StartupInfo.cb = sizeof(info);
    info.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
    info.StartupInfo.hStdOutput = info.StartupInfo.hStdError = file;
    info.lpAttributeList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
    if (!InitializeProcThreadAttributeList(info.lpAttributeList, 1, 0, &bytes) ||
        !UpdateProcThreadAttribute(info.lpAttributeList, 0, PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES,
                                   &caps, sizeof(caps), nullptr, nullptr)) return 12;
    PROCESS_INFORMATION process{};
    BOOL created = CreateProcessW(executable.c_str(), nullptr, nullptr, nullptr, TRUE,
        EXTENDED_STARTUPINFO_PRESENT, nullptr, layout.c_str(), &info.StartupInfo, &process);
    auto error = GetLastError();
    DeleteProcThreadAttributeList(info.lpAttributeList);
    CloseHandle(file);
    if (!created) return static_cast<int>(error);
    CloseHandle(process.hThread);
    HANDLE token{};
    DWORD needed{};
    alignas(void*) BYTE data[256]{};
    const bool matched = OpenProcessToken(process.hProcess, TOKEN_QUERY, &token) &&
        GetTokenInformation(token, TokenAppContainerSid, data, sizeof(data), &needed) &&
        reinterpret_cast<TOKEN_APPCONTAINER_INFORMATION*>(data)->TokenAppContainer &&
        EqualSid(reinterpret_cast<TOKEN_APPCONTAINER_INFORMATION*>(data)->TokenAppContainer,
                 caps.AppContainerSid);
    if (token) CloseHandle(token);
    FreeSid(caps.AppContainerSid);
    bool first = false, second = false;
    const auto deadline = GetTickCount64() + 12000;
    while (WaitForSingleObject(process.hProcess, 80) == WAIT_TIMEOUT)
    {
        if (GetTickCount64() >= deadline)
        {
            TerminateProcess(process.hProcess, ERROR_TIMEOUT);
            break;
        }
        if (!first) first = SampleIsland(process.dwProcessId, false);
        else if (!second) second = SampleIsland(process.dwProcessId, true);
    }
    DWORD result = 1;
    GetExitCodeProcess(process.hProcess, &result);
    CloseHandle(process.hProcess);
    FILE* report = nullptr;
    if (_wfopen_s(&report, output.c_str(), L"a") == 0)
    {
        fprintf(report, "parent=%lu args=%ls child=%lu sidMatch=%d pixelsBefore=%d pixelsAfter=%d result=%lu\n",
                GetCurrentProcessId(), args, process.dwProcessId, matched, first, second, result);
        fclose(report);
    }
    return matched && first && second && result == 0 ? 0 : 13;
}

static void Log(const wchar_t* phase, const wchar_t* arguments)
{
    wchar_t path[MAX_PATH]{};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    const auto log = std::filesystem::path(path).parent_path().parent_path() / L"launch.log";
    FILE* file = nullptr;
    if (_wfopen_s(&file, log.c_str(), L"a, ccs=UTF-8") != 0) return;

    SYSTEMTIME time{};
    GetLocalTime(&time);
    wchar_t name[PACKAGE_FULL_NAME_MAX_LENGTH]{};
    UINT32 length = ARRAYSIZE(name);
    const auto identity = GetCurrentPackageFullName(&length, name);
    wchar_t desktop[128]{};
    DWORD needed = 0;
    GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), UOI_NAME,
                              desktop, sizeof(desktop), &needed);
    BOOL running = FALSE;
    SystemParametersInfoW(SPI_GETSCREENSAVERRUNNING, 0, &running, 0);
    LASTINPUTINFO input{ sizeof(LASTINPUTINFO) };
    GetLastInputInfo(&input);

    DWORD parent = 0;
    PROCESSENTRY32W process{};
    process.dwSize = sizeof(process);
    const auto snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snapshot != INVALID_HANDLE_VALUE)
    {
        if (Process32FirstW(snapshot, &process))
        {
            do
            {
                if (process.th32ProcessID == GetCurrentProcessId())
                    parent = process.th32ParentProcessID;
            } while (!parent && Process32NextW(snapshot, &process));
        }
        if (Process32FirstW(snapshot, &process))
        {
            while (process.th32ProcessID != parent && Process32NextW(snapshot, &process)) {}
        }
        CloseHandle(snapshot);
    }

    fwprintf(file, L"%02u:%02u:%02u.%03u %ls pid=%lu args=[%ls] desktop=%ls running=%d "
                   L"idleMs=%lu parent=%ls package=%ls identityResult=%ld image=%ls\n",
             time.wHour, time.wMinute, time.wSecond, time.wMilliseconds, phase,
             GetCurrentProcessId(), arguments, desktop, running, GetTickCount() - input.dwTime,
             process.th32ProcessID == parent ? process.szExeFile : L"?", name, identity, path);
    fclose(file);
}

static void LogSaverPath(const wchar_t* phase)
{
    wchar_t value[MAX_PATH]{};
    DWORD bytes = sizeof(value);
    auto status = RegGetValueW(HKEY_CURRENT_USER, L"Control Panel\\Desktop", L"SCRNSAVE.EXE",
                               RRF_RT_REG_SZ, nullptr, value, &bytes);
    auto detail = L"read=" + std::to_wstring(status) + L" path=" + value;
    Log(phase, detail.c_str());
}

static int InstallScreenSaverProbe(bool useAlias, bool quotePath)
{
    wchar_t image[MAX_PATH]{}, system[MAX_PATH]{};
    GetModuleFileNameW(nullptr, image, MAX_PATH);
    GetSystemDirectoryW(system, MAX_PATH);
    auto saver = useAlias ? AliasPath() : std::filesystem::path(image).parent_path() / L"OhMyLockScreen.scr";
    if (saver.empty() || GetFileAttributesW(saver.c_str()) == INVALID_FILE_ATTRIBUTES)
        return ERROR_FILE_NOT_FOUND;
    auto launcher = std::filesystem::path(system) / L"rundll32.exe";
    if (!quotePath && saver.wstring().find_first_of(L" \t") != std::wstring::npos)
        return ERROR_INVALID_PARAMETER;
    auto argument = quotePath ? L"\"" + saver.wstring() + L"\"" : saver.wstring();
    auto command = L"rundll32.exe desk.cpl,InstallScreenSaver " + argument;
    Log(L"command", command.c_str());
    LogSaverPath(L"before");
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(launcher.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
                        nullptr, system, &startup, &child)) return GetLastError();
    CloseHandle(child.hThread);
    wchar_t package[PACKAGE_FULL_NAME_MAX_LENGTH]{};
    UINT32 length = ARRAYSIZE(package);
    auto identity = GetPackageFullName(child.hProcess, &length, package);
    auto detail = L"rundll32=" + std::to_wstring(child.dwProcessId) + L" childIdentity=" +
        std::to_wstring(identity) + L" childPackage=" + package;
    Log(L"installer", detail.c_str());
    WaitForSingleObject(child.hProcess, 2500);
    LogSaverPath(L"during");
    WaitForSingleObject(child.hProcess, 10000);
    DWORD result = 0;
    GetExitCodeProcess(child.hProcess, &result);
    CloseHandle(child.hProcess);
    LogSaverPath(L"after");
    return result;
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR arguments, int)
{
    Log(L"start", arguments);
    int result = 0;
    if (!_wcsicmp(arguments, L"/stage")) result = StageSettings();
    else if (!_wcsicmp(arguments, L"/install")) result = InstallScreenSaverProbe(false, true);
    else if (!_wcsicmp(arguments, L"/install-alias")) result = InstallScreenSaverProbe(true, true);
    else if (!_wcsicmp(arguments, L"/install-alias-bare")) result = InstallScreenSaverProbe(true, false);
    else if (!_wcsicmp(arguments, L"/read")) LogSaverPath(L"reopen");
    else if (!_wcsicmp(arguments, L"/activate")) result = ActivateSettings();
    else if (!_wcsicmp(arguments, L"/s") || !_wcsicmp(arguments, L"-s") ||
             !_wcsicmp(arguments, L"/island")) result = StartIsland(arguments);
    auto phase = L"exit=" + std::to_wstring(result);
    Log(phase.c_str(), arguments);
    return result;
}


#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>
#include "resource.h"

static bool ExtractResource(int id, const std::wstring& path)
{
    HRSRC r = FindResourceW(nullptr, MAKEINTRESOURCEW(id), RT_RCDATA);
    if (!r) return false;
    HGLOBAL g = LoadResource(nullptr, r);
    DWORD size = SizeofResource(nullptr, r);
    const void* data = g ? LockResource(g) : nullptr;
    if (!data) return false;
    HANDLE f = CreateFileW(path.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    DWORD w = 0;
    BOOL ok = WriteFile(f, data, size, &w, nullptr);
    CloseHandle(f);
    return ok && w == size;
}

static void RemoveTree(const std::wstring& dir)
{
    DeleteFileW((dir + L"\\out\\SoundMixerAPO.dll").c_str());
    RemoveDirectoryW((dir + L"\\out").c_str());
    DeleteFileW((dir + L"\\apo_setup.ps1").c_str());
    RemoveDirectoryW(dir.c_str());
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR, int)
{
    bool uninstall = false, update = false;
    std::wstring device;
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    for (int i = 1; argv && i < argc; ++i) {
        std::wstring a = argv[i];
        for (auto& c : a) c = (wchar_t)towlower(c);
        if (a == L"/uninstall" || a == L"-uninstall" || a == L"/u") uninstall = true;
        else if (a == L"/update" || a == L"-update") update = true;
        else if ((a == L"/device" || a == L"-device") && i + 1 < argc) device = argv[++i];
    }
    if (argv) LocalFree(argv);

    wchar_t tmp[MAX_PATH];
    GetTempPathW(MAX_PATH, tmp);
    std::wstring dir = std::wstring(tmp) + L"SoundMixerSetup_" + std::to_wstring(GetCurrentProcessId());
    CreateDirectoryW(dir.c_str(), nullptr);
    CreateDirectoryW((dir + L"\\out").c_str(), nullptr);
    if (!ExtractResource(IDR_SETUP_PS1, dir + L"\\apo_setup.ps1") ||
        !ExtractResource(IDR_APO_DLL, dir + L"\\out\\SoundMixerAPO.dll")) {
        RemoveTree(dir);
        return 10;
    }

    wchar_t sysdir[MAX_PATH];
    GetSystemDirectoryW(sysdir, MAX_PATH);
    std::wstring cmd = L"\"" + std::wstring(sysdir) + L"\\WindowsPowerShell\\v1.0\\powershell.exe\" "
                       L"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" +
                       dir + L"\\apo_setup.ps1\"";
    if (uninstall) cmd += L" -Uninstall";
    if (update) cmd += L" -Update";
    if (!device.empty()) cmd += L" -Device \"" + device + L"\"";

    STARTUPINFOW si = {sizeof(si)};
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi = {};
    DWORD code = 11;
    if (CreateProcessW(nullptr, &cmd[0], nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, dir.c_str(), &si, &pi)) {
        WaitForSingleObject(pi.hProcess, INFINITE);
        GetExitCodeProcess(pi.hProcess, &code);
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
    RemoveTree(dir);
    return (int)code;
}

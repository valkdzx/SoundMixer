#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <commctrl.h>
#include <tlhelp32.h>
#include <urlmon.h>
#include <wintrust.h>
#include <softpub.h>
#include <string>
#include <atomic>
#include "resource.h"

#pragma comment(lib, "shlwapi.lib")

static const wchar_t* AppName = L"SoundMixer";
static const wchar_t* AppVersion = L"1.3.0";
static const wchar_t* ExeName = L"SoundMixer.exe";
static const wchar_t* UninstKey = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\SoundMixer";
static const wchar_t* RuntimeUrl = L"https://aka.ms/dotnet/9.0/windowsdesktop-runtime-win-x64.exe";

enum { ID_PRIMARY = 1, ID_CANCEL, ID_DESKTOP, ID_LAUNCH, ID_TEXT, ID_PATH, ID_PROGRESS, ID_STATUS, ID_PRIVACY };
enum { WM_PROGRESS = WM_APP + 1, WM_STATUS, WM_FINISHED };
enum Page { PageWelcome, PageWork, PageDone };

static HINSTANCE g_inst;
static HWND g_wnd, g_text, g_path, g_desktop, g_launch, g_progress, g_status, g_primary, g_cancel, g_privacy;
static const wchar_t* PrivacyUrl = L"https://github.com/valkdzx/SoundMixer/blob/main/PRIVACY.md";
static HFONT g_font, g_titleFont;
static HBRUSH g_white, g_footer;
static HICON g_icon;
static int g_dpi = 96;
static bool g_uninstall, g_quiet, g_working, g_finishedOk;
static Page g_page = PageWelcome;
static std::atomic<bool> g_cancelRequested{false};
static std::wstring g_installDir;
static int g_exitCode;

static int S(int v) { return MulDiv(v, g_dpi, 96); }
static const int W = 520, H = 330, FooterH = 60;

static bool IsEnglishUi()
{
    LANGID l = PRIMARYLANGID(GetUserDefaultUILanguage());
    return l != LANG_RUSSIAN && l != LANG_UKRAINIAN && l != LANG_BELARUSIAN && l != LANG_KAZAK;
}

static const bool g_en = IsEnglishUi();

static const wchar_t* T(const wchar_t* ru, const wchar_t* en) { return g_en ? en : ru; }

static std::wstring KnownDir(REFKNOWNFOLDERID id)
{
    PWSTR p = nullptr;
    std::wstring r;
    if (SUCCEEDED(SHGetKnownFolderPath(id, 0, nullptr, &p))) r = p;
    CoTaskMemFree(p);
    return r;
}

static std::wstring ModulePath()
{
    wchar_t buf[MAX_PATH];
    GetModuleFileNameW(nullptr, buf, MAX_PATH);
    return buf;
}

static std::wstring DirOf(const std::wstring& p)
{
    size_t i = p.find_last_of(L"\\/");
    return i == std::wstring::npos ? L"" : p.substr(0, i);
}

static std::wstring TempDir()
{
    wchar_t tmp[MAX_PATH];
    GetTempPathW(MAX_PATH, tmp);
    return tmp;
}

static void Progress(int pct)
{
    if (g_wnd) PostMessageW(g_wnd, WM_PROGRESS, pct, 0);
}

static void Status(const std::wstring& s)
{
    if (g_wnd) PostMessageW(g_wnd, WM_STATUS, 0, (LPARAM) new std::wstring(s));
}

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

static DWORD ResourceSize(int id)
{
    HRSRC r = FindResourceW(nullptr, MAKEINTRESOURCEW(id), RT_RCDATA);
    return r ? SizeofResource(nullptr, r) : 0;
}

static DWORD RunAndWait(const std::wstring& exe, const std::wstring& args, bool hidden = true)
{
    std::wstring cmd = L"\"" + exe + L"\" " + args;
    STARTUPINFOW si = {sizeof(si)};
    if (hidden) {
        si.dwFlags = STARTF_USESHOWWINDOW;
        si.wShowWindow = SW_HIDE;
    }
    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(nullptr, &cmd[0], nullptr, nullptr, FALSE, hidden ? CREATE_NO_WINDOW : 0, nullptr, nullptr, &si, &pi))
        return (DWORD)-1;
    WaitForSingleObject(pi.hProcess, INFINITE);
    DWORD code = 0;
    GetExitCodeProcess(pi.hProcess, &code);
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return code;
}

static void CloseRunningApp()
{
    HANDLE snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (snap == INVALID_HANDLE_VALUE) return;
    PROCESSENTRY32W pe = {sizeof(pe)};
    for (BOOL ok = Process32FirstW(snap, &pe); ok; ok = Process32NextW(snap, &pe)) {
        if (_wcsicmp(pe.szExeFile, ExeName) != 0) continue;
        if (HANDLE h = OpenProcess(PROCESS_TERMINATE | SYNCHRONIZE, FALSE, pe.th32ProcessID)) {
            TerminateProcess(h, 0);
            WaitForSingleObject(h, 5000);
            CloseHandle(h);
        }
    }
    CloseHandle(snap);
}

static bool HasDesktopRuntime()
{
    std::wstring pattern = KnownDir(FOLDERID_ProgramFiles) + L"\\dotnet\\shared\\Microsoft.WindowsDesktop.App\\9.*";
    WIN32_FIND_DATAW fd;
    HANDLE h = FindFirstFileW(pattern.c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return false;
    bool found = false;
    do {
        if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) found = true;
    } while (!found && FindNextFileW(h, &fd));
    FindClose(h);
    return found;
}

static bool IsTrusted(const std::wstring& path)
{
    WINTRUST_FILE_INFO fi = {sizeof(fi)};
    fi.pcwszFilePath = path.c_str();
    WINTRUST_DATA wd = {sizeof(wd)};
    wd.dwUIChoice = WTD_UI_NONE;
    wd.fdwRevocationChecks = WTD_REVOKE_NONE;
    wd.dwUnionChoice = WTD_CHOICE_FILE;
    wd.pFile = &fi;
    wd.dwStateAction = WTD_STATEACTION_VERIFY;
    GUID action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
    LONG r = WinVerifyTrust(nullptr, &action, &wd);
    wd.dwStateAction = WTD_STATEACTION_CLOSE;
    WinVerifyTrust(nullptr, &action, &wd);
    return r == ERROR_SUCCESS;
}

class DownloadProgress : public IBindStatusCallback
{
public:
    int from = 0, to = 100;
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppv) override
    {
        if (riid == IID_IUnknown || riid == IID_IBindStatusCallback) {
            *ppv = this;
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return 1; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE OnStartBinding(DWORD, IBinding*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetPriority(LONG*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE OnLowResource(DWORD) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnProgress(ULONG done, ULONG total, ULONG, LPCWSTR) override
    {
        if (g_cancelRequested) return E_ABORT;
        if (total > 0) {
            Progress(from + (int)((to - from) * (double)done / total));
            wchar_t buf[128];
            swprintf_s(buf, T(L"Скачиваю .NET Desktop Runtime: %.1f из %.1f МБ", L"Downloading .NET Desktop Runtime: %.1f of %.1f MB"), done / 1048576.0, total / 1048576.0);
            Status(buf);
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE OnStopBinding(HRESULT, LPCWSTR) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE GetBindInfo(DWORD*, BINDINFO*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE OnDataAvailable(DWORD, DWORD, FORMATETC*, STGMEDIUM*) override { return S_OK; }
    HRESULT STDMETHODCALLTYPE OnObjectAvailable(REFIID, IUnknown*) override { return S_OK; }
};

static std::wstring EnsureRuntime(int from, int to)
{
    if (HasDesktopRuntime()) return L"";
    std::wstring file = TempDir() + L"windowsdesktop-runtime-9-x64-" + std::to_wstring(GetCurrentProcessId()) + L".exe";
    DownloadProgress cb;
    cb.from = from;
    cb.to = from + (to - from) * 7 / 10;
    Status(T(L"Скачиваю .NET Desktop Runtime...", L"Downloading .NET Desktop Runtime..."));
    HRESULT hr = URLDownloadToFileW(nullptr, RuntimeUrl, file.c_str(), 0, &cb);
    if (g_cancelRequested) {
        DeleteFileW(file.c_str());
        return T(L"Установка отменена.", L"Installation canceled.");
    }
    if (FAILED(hr)) {
        DeleteFileW(file.c_str());
        return T(L"Не удалось скачать .NET Desktop Runtime 9. Проверьте подключение к интернету.", L"Couldn't download .NET Desktop Runtime 9. Check your internet connection.");
    }
    if (!IsTrusted(file)) {
        DeleteFileW(file.c_str());
        return T(L"Скачанный .NET Desktop Runtime не прошёл проверку подписи.", L"The downloaded .NET Desktop Runtime failed the signature check.");
    }
    Progress(cb.to);
    Status(T(L"Устанавливаю .NET Desktop Runtime...", L"Installing .NET Desktop Runtime..."));
    DWORD code = RunAndWait(file, L"/install /quiet /norestart");
    DeleteFileW(file.c_str());
    if (code != 0 && code != 3010 && code != 1638)
        return T(L"Не удалось установить .NET Desktop Runtime 9 (код ", L"Couldn't install .NET Desktop Runtime 9 (code ") + std::to_wstring(code) + L").";
    Progress(to);
    return L"";
}

static bool CreateShortcut(const std::wstring& lnk, const std::wstring& target)
{
    IShellLinkW* link = nullptr;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&link)))) return false;
    link->SetPath(target.c_str());
    link->SetWorkingDirectory(DirOf(target).c_str());
    link->SetIconLocation(target.c_str(), 0);
    link->SetDescription(T(L"Звуки прямо в микрофон", L"Sounds straight into your microphone"));
    IPersistFile* pf = nullptr;
    bool ok = SUCCEEDED(link->QueryInterface(IID_PPV_ARGS(&pf))) && SUCCEEDED(pf->Save(lnk.c_str(), TRUE));
    if (pf) pf->Release();
    link->Release();
    return ok;
}

static void SetStr(HKEY k, const wchar_t* name, const std::wstring& v)
{
    RegSetValueExW(k, name, 0, REG_SZ, (const BYTE*)v.c_str(), (DWORD)((v.size() + 1) * sizeof(wchar_t)));
}

static void SetDword(HKEY k, const wchar_t* name, DWORD v)
{
    RegSetValueExW(k, name, 0, REG_DWORD, (const BYTE*)&v, sizeof(v));
}

static std::wstring StartMenuLink() { return KnownDir(FOLDERID_CommonPrograms) + L"\\SoundMixer.lnk"; }
static std::wstring DesktopLink() { return KnownDir(FOLDERID_PublicDesktop) + L"\\SoundMixer.lnk"; }

static std::wstring DoInstall(bool desktop)
{
    Status(T(L"Подготовка...", L"Preparing..."));
    Progress(2);
    CloseRunningApp();

    std::wstring err = EnsureRuntime(5, 75);
    if (!err.empty()) return err;
    int base = HasDesktopRuntime() ? 75 : 5;

    Status(T(L"Копирую файлы...", L"Copying files..."));
    SHCreateDirectoryExW(nullptr, g_installDir.c_str(), nullptr);
    std::wstring exe = g_installDir + L"\\" + ExeName;
    if (!ExtractResource(IDR_APP_EXE, exe)) return T(L"Не удалось записать ", L"Couldn't write ") + exe + T(L". Возможно, программа ещё запущена.", L". The app may still be running.");
    Progress(base + (100 - base) * 6 / 10);

    std::wstring uninst = g_installDir + L"\\uninstall.exe";
    std::wstring self = ModulePath();
    if (_wcsicmp(self.c_str(), uninst.c_str()) != 0 && !CopyFileW(self.c_str(), uninst.c_str(), FALSE))
        return T(L"Не удалось записать ", L"Couldn't write ") + uninst + L".";

    wchar_t data[MAX_PATH];
    ExpandEnvironmentStringsW(L"%ProgramData%\\SoundMixer\\installed.json", data, MAX_PATH);
    if (GetFileAttributesW(data) != INVALID_FILE_ATTRIBUTES) {
        Status(T(L"Обновляю APO на микрофонах...", L"Updating APO on microphones..."));
        std::wstring apo = TempDir() + L"SoundMixerAPO-Setup-" + std::to_wstring(GetCurrentProcessId()) + L".exe";
        if (ExtractResource(IDR_APO_SETUP, apo)) {
            RunAndWait(apo, L"/update");
            DeleteFileW(apo.c_str());
        }
    }

    Status(T(L"Создаю ярлыки...", L"Creating shortcuts..."));
    CreateShortcut(StartMenuLink(), exe);
    if (desktop) CreateShortcut(DesktopLink(), exe);
    else DeleteFileW(DesktopLink().c_str());
    Progress(base + (100 - base) * 8 / 10);

    Status(T(L"Регистрирую программу...", L"Registering the app..."));
    HKEY k;
    if (RegCreateKeyExW(HKEY_LOCAL_MACHINE, UninstKey, 0, nullptr, 0, KEY_WRITE | KEY_WOW64_64KEY, nullptr, &k, nullptr) == ERROR_SUCCESS) {
        SetStr(k, L"DisplayName", AppName);
        SetStr(k, L"DisplayVersion", AppVersion);
        SetStr(k, L"Publisher", L"valkdz");
        SetStr(k, L"Comments", T(L"Звуки прямо в микрофон", L"Sounds straight into your microphone"));
        SetStr(k, L"DisplayIcon", exe + L",0");
        SetStr(k, L"InstallLocation", g_installDir);
        SetStr(k, L"UninstallString", L"\"" + uninst + L"\" /uninstall");
        SetStr(k, L"QuietUninstallString", L"\"" + uninst + L"\" /uninstall /quiet");
        SetDword(k, L"NoModify", 1);
        SetDword(k, L"NoRepair", 1);
        SetDword(k, L"EstimatedSize", (ResourceSize(IDR_APP_EXE) + 1023) / 1024 + 300);
        RegCloseKey(k);
    }
    Progress(100);
    Status(T(L"Готово", L"Done"));
    return L"";
}

static void DeleteTree(const std::wstring& dir)
{
    std::wstring from = dir;
    from.push_back(L'\0');
    SHFILEOPSTRUCTW op = {};
    op.wFunc = FO_DELETE;
    op.pFrom = from.c_str();
    op.fFlags = FOF_NO_UI;
    SHFileOperationW(&op);
}

static std::wstring DoUninstall()
{
    Status(T(L"Закрываю SoundMixer...", L"Closing SoundMixer..."));
    Progress(5);
    CloseRunningApp();

    std::wstring data = KnownDir(FOLDERID_ProgramData) + L"\\SoundMixer";
    if (GetFileAttributesW((data + L"\\installed.json").c_str()) != INVALID_FILE_ATTRIBUTES) {
        Status(T(L"Удаляю APO и возвращаю настройки микрофонов...", L"Removing APO and restoring microphone settings..."));
        Progress(20);
        std::wstring apo = TempDir() + L"SoundMixerAPO-Setup-" + std::to_wstring(GetCurrentProcessId()) + L".exe";
        if (ExtractResource(IDR_APO_SETUP, apo)) {
            DWORD code = RunAndWait(apo, L"/uninstall");
            DeleteFileW(apo.c_str());
            if (code != 0) return T(L"Не удалось удалить APO (код ", L"Couldn't remove APO (code ") + std::to_wstring(code) + T(L"). Подробности в ", L"). Details in ") + data + L"\\setup.log";
        }
    }
    Progress(70);

    Status(T(L"Удаляю файлы...", L"Removing files..."));
    HKEY run;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Run", 0, KEY_SET_VALUE, &run) == ERROR_SUCCESS) {
        RegDeleteValueW(run, AppName);
        RegCloseKey(run);
    }
    DeleteFileW(StartMenuLink().c_str());
    DeleteFileW(DesktopLink().c_str());
    for (int i = 0; i < 20; ++i) {
        DeleteFileW((g_installDir + L"\\uninstall.exe").c_str());
        if (GetFileAttributesW((g_installDir + L"\\uninstall.exe").c_str()) == INVALID_FILE_ATTRIBUTES) break;
        Sleep(250);
    }
    DeleteTree(g_installDir);
    DeleteTree(data);
    RegDeleteKeyExW(HKEY_LOCAL_MACHINE, UninstKey, KEY_WOW64_64KEY, 0);
    Progress(100);
    Status(T(L"Готово", L"Done"));
    return L"";
}

static void LaunchAsUser(const std::wstring& exe)
{
    std::wstring arg = L"\"" + exe + L"\"";
    ShellExecuteW(nullptr, L"open", L"explorer.exe", arg.c_str(), nullptr, SW_SHOWNORMAL);
}

static DWORD WINAPI Worker(LPVOID desktop)
{
    CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    std::wstring err = g_uninstall ? DoUninstall() : DoInstall(desktop != nullptr);
    CoUninitialize();
    if (g_wnd) PostMessageW(g_wnd, WM_FINISHED, err.empty(), (LPARAM) new std::wstring(err));
    else g_exitCode = err.empty() ? 0 : 1;
    return 0;
}

static void ShowPage(Page p)
{
    g_page = p;
    bool welcome = p == PageWelcome, work = p == PageWork, done = p == PageDone;
    int textH = (welcome && !g_uninstall) || work ? 22 : 66;
    SetWindowPos(g_text, nullptr, S(28), S(104), S(W - 56), S(textH), SWP_NOZORDER);
    ShowWindow(g_path, welcome && !g_uninstall ? SW_SHOW : SW_HIDE);
    ShowWindow(g_desktop, welcome && !g_uninstall ? SW_SHOW : SW_HIDE);
    ShowWindow(g_privacy, welcome && !g_uninstall ? SW_SHOW : SW_HIDE);
    ShowWindow(g_progress, work ? SW_SHOW : SW_HIDE);
    ShowWindow(g_status, work ? SW_SHOW : SW_HIDE);
    ShowWindow(g_launch, done && g_finishedOk && !g_uninstall ? SW_SHOW : SW_HIDE);
    EnableWindow(g_primary, !work);
    EnableWindow(g_cancel, !work || !g_uninstall);
    if (welcome) {
        SetWindowTextW(g_text, g_uninstall
            ? T(L"SoundMixer будет удалён с компьютера. Если установлен APO, настройки микрофонов вернутся к исходным. Ваши звуки и настройки программы останутся.", L"SoundMixer will be removed from this computer. If APO is installed, microphone settings go back to the original. Your sounds and app settings are kept.")
            : T(L"Программа будет установлена в папку:", L"SoundMixer will be installed to:"));
        SetWindowTextW(g_primary, g_uninstall ? T(L"Удалить", L"Uninstall") : T(L"Установить", L"Install"));
        SetWindowTextW(g_cancel, T(L"Отмена", L"Cancel"));
    } else if (work) {
        SetWindowTextW(g_text, g_uninstall ? T(L"Удаление SoundMixer...", L"Uninstalling SoundMixer...") : T(L"Установка SoundMixer...", L"Installing SoundMixer..."));
        SetWindowTextW(g_primary, g_uninstall ? T(L"Удалить", L"Uninstall") : T(L"Установить", L"Install"));
        SetWindowTextW(g_cancel, T(L"Отмена", L"Cancel"));
    } else {
        SetWindowTextW(g_primary, T(L"Готово", L"Done"));
        ShowWindow(g_cancel, SW_HIDE);
    }
}

static HWND Child(const wchar_t* cls, const wchar_t* text, DWORD style, int x, int y, int w, int h, int id)
{
    HWND c = CreateWindowExW(0, cls, text, WS_CHILD | WS_VISIBLE | style, S(x), S(y), S(w), S(h), g_wnd, (HMENU)(INT_PTR)id, g_inst, nullptr);
    SendMessageW(c, WM_SETFONT, (WPARAM)g_font, TRUE);
    return c;
}


static LRESULT CALLBACK WndProc(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp)
{
    switch (msg) {
    case WM_CREATE: {
        g_wnd = hwnd;
        g_text = Child(L"STATIC", L"", 0, 28, 104, W - 56, 44, ID_TEXT);
        g_path = Child(L"STATIC", g_installDir.c_str(), SS_PATHELLIPSIS, 28, 128, W - 56, 22, ID_PATH);
        g_desktop = Child(L"BUTTON", T(L"Создать ярлык на рабочем столе", L"Create a desktop shortcut"), BS_AUTOCHECKBOX | WS_TABSTOP, 28, 168, W - 56, 24, ID_DESKTOP);
        SendMessageW(g_desktop, BM_SETCHECK, BST_CHECKED, 0);
        g_privacy = Child(WC_LINK, T(L"Программа проверяет обновления на GitHub (можно выключить). Если нет .NET, установщик скачает его с сайта Microsoft. <a>Конфиденциальность</a>",
                                     L"The app checks GitHub for updates (can be turned off). If .NET is missing, the installer downloads it from Microsoft. <a>Privacy</a>"),
                          WS_TABSTOP, 28, 200, W - 56, 60, ID_PRIVACY);
        g_status = Child(L"STATIC", L"", SS_ENDELLIPSIS, 28, 150, W - 56, 22, ID_STATUS);
        g_progress = Child(PROGRESS_CLASSW, L"", 0, 28, 178, W - 56, 8, ID_PROGRESS);
        SendMessageW(g_progress, PBM_SETRANGE32, 0, 100);
        g_launch = Child(L"BUTTON", T(L"Запустить SoundMixer", L"Launch SoundMixer"), BS_AUTOCHECKBOX | WS_TABSTOP, 28, 180, W - 56, 24, ID_LAUNCH);
        SendMessageW(g_launch, BM_SETCHECK, BST_CHECKED, 0);
        g_primary = Child(L"BUTTON", L"", BS_DEFPUSHBUTTON | WS_TABSTOP, W - 28 - 104 - 8 - 96, H - FooterH + 14, 104, 32, ID_PRIMARY);
        g_cancel = Child(L"BUTTON", L"", BS_PUSHBUTTON | WS_TABSTOP, W - 28 - 96, H - FooterH + 14, 96, 32, ID_CANCEL);
        ShowPage(PageWelcome);
        SetFocus(g_primary);
        return 0;
    }
    case WM_CTLCOLORSTATIC:
    case WM_CTLCOLORBTN:
        SetBkColor((HDC)wp, RGB(255, 255, 255));
        SetTextColor((HDC)wp, (HWND)lp == g_status || (HWND)lp == g_privacy ? RGB(96, 96, 96) : RGB(26, 26, 26));
        return (LRESULT)g_white;
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT: {
        PAINTSTRUCT ps;
        HDC dc = BeginPaint(hwnd, &ps);
        RECT rc;
        GetClientRect(hwnd, &rc);
        FillRect(dc, &rc, g_white);
        RECT foot = rc;
        foot.top = rc.bottom - S(FooterH);
        FillRect(dc, &foot, g_footer);
        RECT line = foot;
        line.bottom = line.top + 1;
        HBRUSH lb = CreateSolidBrush(RGB(229, 229, 229));
        FillRect(dc, &line, lb);
        DeleteObject(lb);
        DrawIconEx(dc, S(28), S(28), g_icon, S(48), S(48), 0, nullptr, DI_NORMAL);
        SetBkMode(dc, TRANSPARENT);
        HGDIOBJ old = SelectObject(dc, g_titleFont);
        SetTextColor(dc, RGB(20, 20, 20));
        RECT t = {S(92), S(28), rc.right - S(28), S(58)};
        DrawTextW(dc, AppName, -1, &t, DT_SINGLELINE | DT_LEFT | DT_VCENTER);
        SelectObject(dc, g_font);
        SetTextColor(dc, RGB(96, 96, 96));
        RECT st = {S(92), S(56), rc.right - S(28), S(78)};
        std::wstring sub = std::wstring(T(L"Звуки прямо в микрофон · версия ", L"Sounds straight into your microphone · version ")) + AppVersion;
        DrawTextW(dc, sub.c_str(), -1, &st, DT_SINGLELINE | DT_LEFT | DT_VCENTER);
        SelectObject(dc, old);
        EndPaint(hwnd, &ps);
        return 0;
    }
    case WM_NOTIFY: {
        auto* nm = (NMHDR*)lp;
        if (nm->idFrom == ID_PRIVACY && (nm->code == NM_CLICK || nm->code == NM_RETURN))
            ShellExecuteW(hwnd, L"open", PrivacyUrl, nullptr, nullptr, SW_SHOWNORMAL);
        return 0;
    }
    case WM_COMMAND:
        if (LOWORD(wp) == ID_PRIMARY) {
            if (g_page == PageWelcome) {
                ShowPage(PageWork);
                bool desktop = SendMessageW(g_desktop, BM_GETCHECK, 0, 0) == BST_CHECKED;
                g_working = true;
                CloseHandle(CreateThread(nullptr, 0, Worker, desktop ? (LPVOID)1 : nullptr, 0, nullptr));
            } else if (g_page == PageDone) {
                if (g_finishedOk && !g_uninstall && SendMessageW(g_launch, BM_GETCHECK, 0, 0) == BST_CHECKED)
                    LaunchAsUser(g_installDir + L"\\" + ExeName);
                DestroyWindow(hwnd);
            }
        } else if (LOWORD(wp) == ID_CANCEL) {
            SendMessageW(hwnd, WM_CLOSE, 0, 0);
        }
        return 0;
    case WM_PROGRESS:
        SendMessageW(g_progress, PBM_SETPOS, wp, 0);
        return 0;
    case WM_STATUS: {
        auto* s = (std::wstring*)lp;
        SetWindowTextW(g_status, s->c_str());
        delete s;
        return 0;
    }
    case WM_FINISHED: {
        auto* err = (std::wstring*)lp;
        g_working = false;
        g_finishedOk = wp != 0;
        g_exitCode = g_finishedOk ? 0 : 1;
        if (g_finishedOk)
            SetWindowTextW(g_text, g_uninstall ? T(L"SoundMixer удалён.", L"SoundMixer has been removed.") : T(L"SoundMixer установлен. При первом запуске откроется мастер настройки: в нём можно выбрать микрофон и установить APO.", L"SoundMixer is installed. The setup wizard opens on first launch: there you can pick a microphone and install APO."));
        else
            SetWindowTextW(g_text, (std::wstring(g_uninstall ? T(L"Удаление не завершено. ", L"Uninstall didn't finish. ") : T(L"Установка не завершена. ", L"Installation didn't finish. ")) + *err).c_str());
        delete err;
        ShowPage(PageDone);
        return 0;
    }
    case WM_CLOSE:
        if (g_working) {
            if (!g_uninstall && MessageBoxW(hwnd, T(L"Прервать установку?", L"Cancel the installation?"), AppName, MB_YESNO | MB_ICONQUESTION) == IDYES)
                g_cancelRequested = true;
            return 0;
        }
        DestroyWindow(hwnd);
        return 0;
    case WM_DESTROY:
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(hwnd, msg, wp, lp);
}

static bool RelaunchFromTemp(const std::wstring& args)
{
    std::wstring copy = TempDir() + L"SoundMixer-Uninstall-" + std::to_wstring(GetCurrentProcessId()) + L".exe";
    if (!CopyFileW(ModulePath().c_str(), copy.c_str(), FALSE)) return false;
    std::wstring cmd = L"\"" + copy + L"\" " + args + L" /fromtemp " + std::to_wstring(GetCurrentProcessId());
    STARTUPINFOW si = {sizeof(si)};
    PROCESS_INFORMATION pi = {};
    if (!CreateProcessW(nullptr, &cmd[0], nullptr, nullptr, FALSE, 0, nullptr, TempDir().c_str(), &si, &pi)) return false;
    if (g_quiet) {
        WaitForSingleObject(pi.hProcess, INFINITE);
        DWORD code = 0;
        GetExitCodeProcess(pi.hProcess, &code);
        g_exitCode = (int)code;
    }
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return true;
}

static void ScheduleSelfDelete()
{
    wchar_t sys[MAX_PATH];
    GetSystemDirectoryW(sys, MAX_PATH);
    std::wstring cmd = L"\"" + std::wstring(sys) + L"\\cmd.exe\" /c ping -n 3 127.0.0.1 >nul & del /f /q \"" + ModulePath() + L"\"";
    STARTUPINFOW si = {sizeof(si)};
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(nullptr, &cmd[0], nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, TempDir().c_str(), &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

static std::wstring InstalledDir()
{
    wchar_t buf[MAX_PATH] = {};
    DWORD size = sizeof(buf);
    if (RegGetValueW(HKEY_LOCAL_MACHINE, UninstKey, L"InstallLocation", RRF_RT_REG_SZ | RRF_SUBKEY_WOW6464KEY, nullptr, buf, &size) == ERROR_SUCCESS && buf[0])
        return buf;
    return KnownDir(FOLDERID_ProgramFiles) + L"\\SoundMixer";
}

int WINAPI wWinMain(HINSTANCE inst, HINSTANCE, LPWSTR, int)
{
    g_inst = inst;
    bool fromTemp = false;
    DWORD parentPid = 0;
    bool noDesktop = false;
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    for (int i = 1; argv && i < argc; ++i) {
        std::wstring a = argv[i];
        for (auto& c : a) c = (wchar_t)towlower(c);
        if (a == L"/uninstall" || a == L"/u") g_uninstall = true;
        else if (a == L"/quiet" || a == L"/silent" || a == L"/s") g_quiet = true;
        else if (a == L"/nodesktop") noDesktop = true;
        else if (a == L"/fromtemp") {
            fromTemp = true;
            if (i + 1 < argc) parentPid = wcstoul(argv[++i], nullptr, 10);
        }
    }
    if (argv) LocalFree(argv);

    g_installDir = InstalledDir();

    if (g_uninstall && !fromTemp) {
        std::wstring args = L"/uninstall";
        if (g_quiet) args += L" /quiet";
        if (RelaunchFromTemp(args)) return g_exitCode;
    }
    if (fromTemp && parentPid) {
        if (HANDLE p = OpenProcess(SYNCHRONIZE, FALSE, parentPid)) {
            WaitForSingleObject(p, 10000);
            CloseHandle(p);
        }
    }

    HANDLE mutex = CreateMutexW(nullptr, TRUE, L"SoundMixer_Setup");
    if (GetLastError() == ERROR_ALREADY_EXISTS) {
        if (!g_quiet) MessageBoxW(nullptr, T(L"Установка SoundMixer уже запущена.", L"SoundMixer setup is already running."), AppName, MB_ICONINFORMATION);
        return 2;
    }

    if (g_quiet) {
        Worker(noDesktop ? nullptr : (LPVOID)1);
        if (fromTemp) ScheduleSelfDelete();
        CloseHandle(mutex);
        return g_exitCode;
    }

    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    g_dpi = (int)GetDpiForSystem();
    INITCOMMONCONTROLSEX icc = {sizeof(icc), ICC_PROGRESS_CLASS | ICC_STANDARD_CLASSES | ICC_LINK_CLASS};
    InitCommonControlsEx(&icc);

    g_font = CreateFontW(-MulDiv(10, g_dpi, 72), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
    g_titleFont = CreateFontW(-MulDiv(17, g_dpi, 72), 0, 0, 0, FW_SEMIBOLD, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
    g_white = CreateSolidBrush(RGB(255, 255, 255));
    g_footer = CreateSolidBrush(RGB(243, 243, 243));
    g_icon = (HICON)LoadImageW(inst, MAKEINTRESOURCEW(IDI_APP), IMAGE_ICON, S(48), S(48), 0);

    WNDCLASSEXW wc = {sizeof(wc)};
    wc.lpfnWndProc = WndProc;
    wc.hInstance = inst;
    wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    wc.hIcon = LoadIconW(inst, MAKEINTRESOURCEW(IDI_APP));
    wc.hIconSm = (HICON)LoadImageW(inst, MAKEINTRESOURCEW(IDI_APP), IMAGE_ICON, GetSystemMetrics(SM_CXSMICON), GetSystemMetrics(SM_CYSMICON), 0);
    wc.lpszClassName = L"SoundMixerSetup";
    RegisterClassExW(&wc);

    DWORD style = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
    RECT r = {0, 0, S(W), S(H)};
    AdjustWindowRectExForDpi(&r, style, FALSE, 0, g_dpi);
    int ww = r.right - r.left, wh = r.bottom - r.top;
    RECT work;
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &work, 0);
    std::wstring title = g_uninstall ? T(L"Удаление SoundMixer", L"Uninstall SoundMixer") : T(L"Установка SoundMixer", L"SoundMixer Setup");
    HWND hwnd = CreateWindowExW(0, wc.lpszClassName, title.c_str(), style,
                                work.left + (work.right - work.left - ww) / 2, work.top + (work.bottom - work.top - wh) / 2,
                                ww, wh, nullptr, nullptr, inst, nullptr);
    ShowWindow(hwnd, SW_SHOW);
    UpdateWindow(hwnd);

    MSG m;
    while (GetMessageW(&m, nullptr, 0, 0)) {
        if (!IsDialogMessageW(hwnd, &m)) {
            TranslateMessage(&m);
            DispatchMessageW(&m);
        }
    }
    g_wnd = nullptr;
    if (fromTemp) ScheduleSelfDelete();
    CloseHandle(mutex);
    return g_exitCode;
}

#include "guids.h"
#include <windows.h>
#include <wchar.h>
#include <detours/detours.h>
#include <psapi.h>
#include <cwchar>
#include <cstdio>

namespace {
    void Log(const wchar_t* fmt, ...) {
        va_list args; va_start(args, fmt);
        wchar_t buf[512]; vswprintf_s(buf, fmt, args); va_end(args);
        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            char out[512]; WideCharToMultiByte(CP_UTF8, 0, buf, -1, out, 512, nullptr, nullptr);
            DWORD w = 0; WriteFile(h, out, (DWORD)strlen(out), &w, nullptr);
            CloseHandle(h);
        }
    }

    extern "C" LRESULT CALLBACK KikiTbHookProc(int code, WPARAM wParam, LPARAM lParam) {
        return CallNextHookEx(nullptr, code, wParam, lParam);
    }

    int Fail(int code, const wchar_t* msg) {
        Log(L"FAIL: %s (err=%lu)\n", msg, GetLastError());
        return code;
    }

        bool AnyKikiTbModuleLoaded(HANDLE process) {
        HMODULE mods[1024]; DWORD needed = 0;
        if (!EnumProcessModules(process, mods, sizeof(mods), &needed)) return true;  // fail-closed
        wchar_t base[MAX_PATH];
        const DWORD listed = needed / sizeof(HMODULE);
        const DWORD count = listed < 1024 ? listed : 1024;
        for (DWORD i = 0; i < count; i++) {
            if (GetModuleBaseNameW(process, mods[i], base, MAX_PATH) &&
                wcsncmp(base, L"KikiTbSvc", 9) == 0) return true;
        }
        return false;
    }

    bool ModuleLoaded(HANDLE process, const wchar_t* name) {
        HMODULE mods[1024]; DWORD needed = 0;
        if (!EnumProcessModules(process, mods, sizeof(mods), &needed)) return false;
        wchar_t base[MAX_PATH];
        const DWORD listed = needed / sizeof(HMODULE);
        const DWORD count = listed < 1024 ? listed : 1024;
        for (DWORD i = 0; i < count; i++) {
            if (GetModuleBaseNameW(process, mods[i], base, MAX_PATH) && _wcsicmp(base, name) == 0) return true;
        }
        return false;
    }
}

int wmain(int argc, wchar_t* argv[]) {
    fwprintf(stderr, L"=== injector start argc=%d ===\n", argc);
    fflush(stderr);
    Log(L"=== injector start ===\n");
    if (argc < 2) { Log(L"no dll path arg\n"); return 1; }
    const wchar_t* dllPath = argv[1];
    Log(L"dll=%s\n", dllPath);

    HWND taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
    if (!taskbar) return Fail(2, L"Shell_TrayWnd not found");
    Log(L"taskbar hwnd=%p\n", taskbar);

    DWORD pid = 0;
    const DWORD tid = GetWindowThreadProcessId(taskbar, &pid);
    if (!tid) return Fail(2, L"no thread");
    Log(L"pid=%lu tid=%lu\n", pid, tid);

    HANDLE process = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ | PROCESS_VM_OPERATION | PROCESS_VM_WRITE, FALSE, pid);
    if (!process) return Fail(3, L"OpenProcess(write) failed");
    // Explorer pins the DLL after the first injection, so a second one never runs DllMain again
    // and nothing would signal the ready event: the wait would just time out.
    const wchar_t* dllName = wcsrchr(dllPath, L'\\');
        dllName = dllName ? dllName + 1 : dllPath;
        if (AnyKikiTbModuleLoaded(process) || ModuleLoaded(process, dllName)) {
        CloseHandle(process);
        // K-06: «модуль загружен» ещё не значит «сервис жив». Проверяем командный
        // канал: если MMF нет — DLL висит в explorer мёртвым грузом, нужен рестарт.
        if (!OpenFileMappingW(FILE_MAP_READ, FALSE, KikiTb::SharedName)) {
            Log(L"REFUSED: module loaded but command MMF missing (service dead)\n");
            wprintf(L"KikiTbInject: module loaded but service is dead - restart explorer\n");
            return 5;
        }
        Log(L"REFUSED: KikiTb module already loaded in explorer (tap busy)\n");
        wprintf(L"KikiTbInject: TAP already installed\n");
        return 0;
    }
    uint32_t marker = 0x4B544221;
    BOOL copied = DetourCopyPayloadToProcess(process, KikiTb::PayloadId, &marker, sizeof(marker));
    DWORD copyErr = copied ? 0 : GetLastError();
    CloseHandle(process);
    fwprintf(stderr, L"DetourCopyPayloadToProcess: %d (err=%lu)\n", copied, copyErr);
    fflush(stderr);

    HMODULE self = LoadLibraryW(dllPath);
    if (!self) return Fail(3, L"LoadLibraryW(dll) failed");
    Log(L"LoadLibrary OK, hmod=%p\n", self);
    auto hookProc = reinterpret_cast<HOOKPROC>(GetProcAddress(self, "KikiTbHookProc"));
    if (!hookProc) { FreeLibrary(self); return Fail(3, L"KikiTbHookProc not exported"); }
    Log(L"hookProc=%p\n", hookProc);

    HHOOK hook = SetWindowsHookExW(WH_CALLWNDPROC, hookProc, self, tid);
    if (!hook) { FreeLibrary(self); return Fail(3, L"SetWindowsHookEx failed"); }
    Log(L"hook installed, hhook=%p\n", hook);

    HANDLE ready = CreateEventW(nullptr, TRUE, FALSE, KikiTb::ReadyEvent);
    // Reset in case a previous run left it signaled.
    ResetEvent(ready);
    if (!ready) { UnhookWindowsHookEx(hook); FreeLibrary(self); return Fail(3, L"CreateEvent failed"); }

    SendNotifyMessageW(taskbar, WM_NULL, 0, 0);
    Log(L"WM_NULL sent, waiting ready event...\n");

    DWORD wait = WaitForSingleObject(ready, 90000);
    if (wait == WAIT_TIMEOUT) {
        UnhookWindowsHookEx(hook); CloseHandle(ready); FreeLibrary(self);
        Log(L"TIMEOUT waiting ready event\n");
        return 4;
    }
    UnhookWindowsHookEx(hook);
    CloseHandle(ready);
    FreeLibrary(self);
    Log(L"SUCCESS: TAP ready\n");
    wprintf(L"KikiTbInject: TAP installed\n");
    return 0;
}

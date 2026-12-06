#include "tapsite.hpp"
#include "service.hpp"
#include "guids.h"
#include "simplefactory.hpp"
#include <windows.h>
#include <wrl/implements.h>
#include <wrl/client.h>
#include <cstdio>

#include "guids.h"
#include <detours/detours.h>
#include <string>

extern "C" BOOL WINAPI DllMain(HMODULE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        DisableThreadLibraryCalls(module);
        wchar_t exe[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, exe, MAX_PATH);
        // Логируем всегда.
        HANDLE log = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (log != INVALID_HANDLE_VALUE) {
            char buf[512];
            WideCharToMultiByte(CP_UTF8, 0, exe, -1, buf, 512, nullptr, nullptr);
            char out[768];
            sprintf_s(out, "DllMain attach: exe=%s\\r\\n", buf);
            DWORD w = 0; WriteFile(log, out, (DWORD)strlen(out), &w, nullptr);
            CloseHandle(log);
        }
        // Payload-guard как в TTB: инжектор кладёт payload в explorer.
        void* payload = DetourFindPayloadEx(KikiTb::PayloadId, nullptr);
        // Fallback: имя процесса без учёта регистра.
        std::wstring lower = exe;
        for (auto& c : lower) if (c >= L'A' && c <= L'Z') c += 32;
        bool isExplorer = (lower.find(L"explorer.exe") != std::wstring::npos) || (payload != nullptr);

        if (!isExplorer) {
            HANDLE log2 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA,
                FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (log2 != INVALID_HANDLE_VALUE) {
                const char* m = "Not explorer, skipping\\r\\n";
                DWORD w = 0; WriteFile(log2, m, (DWORD)strlen(m), &w, nullptr);
                CloseHandle(log2);
            }
            return TRUE;
        }
        HANDLE log3 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (log3 != INVALID_HANDLE_VALUE) {
            const char* m = "Payload found, starting install\\r\\n";
            DWORD w = 0; WriteFile(log3, m, (DWORD)strlen(m), &w, nullptr);
            CloseHandle(log3);
        }
        // Beam шаг 1: закрепить DLL до запуска долгоживущих workers.
        HMODULE pinned{};
        GetModuleHandleExW(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
            reinterpret_cast<LPCWSTR>(&KikiTb::InstallTAP), &pinned);
        HANDLE thread = CreateThread(nullptr, 0,
            [](void*) -> DWORD {
                HRESULT hr = KikiTb::InstallTAP();
                HANDLE log4 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA,
                    FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (log4 != INVALID_HANDLE_VALUE) {
                    char buf[128];
                    sprintf_s(buf, "InstallTAP returned 0x%08X\\r\\n", (unsigned)hr);
                    DWORD w = 0; WriteFile(log4, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(log4);
                }
                return static_cast<DWORD>(hr);
            }, nullptr, 0, nullptr);
        if (thread) CloseHandle(thread);
    } else if (reason == DLL_PROCESS_DETACH) {
        // Signal + detach без join: join под loader lock = зависание панели.
        KikiTb::AppearanceService::Instance().ShutdownNoJoin();
        HANDLE log = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (log != INVALID_HANDLE_VALUE) {
            const char* m = "DllMain detach\\r\\n";
            DWORD w = 0; WriteFile(log, m, (DWORD)strlen(m), &w, nullptr);
            CloseHandle(log);
        }
    }
    return TRUE;
}

extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID riid, LPVOID* target) {
    HANDLE log = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ,
        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (log != INVALID_HANDLE_VALUE) {
        char buf[256];
        sprintf_s(buf, "DllGetClassObject called, clsid match=%d\r\n", clsid == KikiTb::TapSiteId);
        DWORD w = 0; WriteFile(log, buf, (DWORD)strlen(buf), &w, nullptr);
        CloseHandle(log);
    }
    if (clsid != KikiTb::TapSiteId) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = winrt::make<KikiTb::SimpleFactory<KikiTb::TAPSite>>();
    return factory.as(riid, target);
}

extern "C" LRESULT CALLBACK KikiTbHookProc(int code, WPARAM wParam, LPARAM lParam) {
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

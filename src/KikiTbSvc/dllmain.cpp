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
        // Под loader lock файловый I/O запрещён (риск дедлока) — логируем в дебаг-канал.
        wchar_t attachMsg[MAX_PATH + 32];
        swprintf_s(attachMsg, L"DllMain attach: exe=%s\n", exe);
        OutputDebugStringW(attachMsg);
        // Payload-guard как в TTB: инжектор кладёт payload в explorer.
        void* payload = DetourFindPayloadEx(KikiTb::PayloadId, nullptr);
        // Fallback: имя процесса без учёта регистра.
        std::wstring lower = exe;
        for (auto& c : lower) if (c >= L'A' && c <= L'Z') c += 32;
        bool isExplorer = (lower.find(L"explorer.exe") != std::wstring::npos) || (payload != nullptr);

        if (!isExplorer) {
            OutputDebugStringW(L"Not explorer, skipping\n");
            return TRUE;
        }
        OutputDebugStringW(L"Payload found, starting install\n");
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
        OutputDebugStringW(L"DllMain detach\n");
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

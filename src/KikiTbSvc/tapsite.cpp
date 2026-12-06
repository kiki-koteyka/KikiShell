#include "tapsite.hpp"
#include "visualtree.hpp"
#include "service.hpp"
#include "TaskbarAppearanceService.h"
#include <windows.h>
#include <wrl/client.h>
#include <atomic>
#include <string>
#include <thread>

namespace KikiTb {

    namespace {
        std::atomic<bool> g_installed{ false };
        Microsoft::WRL::ComPtr<VisualTreeWatcher> g_watcher;
        Microsoft::WRL::ComPtr<TaskbarAppearanceService> g_comService;
        wil::unique_event_nothrow g_readyEvent;

        using PFN_IXDE = HRESULT(WINAPI*)(
            LPCWSTR connectionName, DWORD pid, LPCWSTR basePath, LPCWSTR tapPath,
            const GUID& tapClsid, LPCWSTR initData);

        PFN_IXDE ResolveIxde() {
            HMODULE wux = LoadLibraryExW(L"Windows.UI.Xaml.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
            if (!wux) return nullptr;
            return reinterpret_cast<PFN_IXDE>(GetProcAddress(wux, "InitializeXamlDiagnosticsEx"));
        }

        std::wstring OwnPath() {
            HMODULE self = nullptr;
            if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS
                | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                reinterpret_cast<LPCWSTR>(&OwnPath), &self)) return {};
            wchar_t path[MAX_PATH] = {};
            if (!GetModuleFileNameW(self, path, MAX_PATH)) return {};
            return path;
        }
    }

    wil::unique_event_nothrow TAPSite::GetReadyEvent() {
        wil::unique_event_nothrow readyEvent;
        HRESULT hr = readyEvent.create(wil::EventOptions::ManualReset, ReadyEvent);
        return readyEvent;
    }

    HRESULT TAPSite::SetSite(IUnknown* site) {
        OutputDebugStringA("KikiTb: SetSite called\n");

        Microsoft::WRL::ComPtr<IXamlDiagnostics> diagnostics;
        HRESULT hr = site ? site->QueryInterface(IID_PPV_ARGS(&diagnostics)) : E_POINTER;

        OutputDebugStringA("KikiTb: QI done\n");

        if (FAILED(hr)) return hr;

        OutputDebugStringA("KikiTb: calling GetReadyEvent\n");
        g_readyEvent = GetReadyEvent();

        AppearanceService::Instance().StartServer();

        OutputDebugStringA("KikiTb: calling SetDiagnostics\n");
        AppearanceService::Instance().SetDiagnostics(diagnostics);

        OutputDebugStringA("KikiTb: calling Make TaskbarAppearanceService\n");
        g_comService = Microsoft::WRL::Make<TaskbarAppearanceService>();

        OutputDebugStringA("KikiTb: calling Make VisualTreeWatcher\n");
        // Signal ready immediately so injector doesn't timeout.
        if (g_readyEvent) {
            BOOL r = SetEvent(g_readyEvent.get());
            HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h != INVALID_HANDLE_VALUE) {
                char buf[128];
                sprintf_s(buf, "SetSite: SetEvent ready=%d (handle=%p) err=%lu\r\n", r, g_readyEvent.get(), GetLastError());
                DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                CloseHandle(h);
            }
        } else {
            HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h != INVALID_HANDLE_VALUE) {
                const char* m = "SetSite: g_readyEvent is null!\r\n";
                DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
                CloseHandle(h);
            }
        }
        g_watcher = Microsoft::WRL::Make<VisualTreeWatcher>(diagnostics, nullptr);

        OutputDebugStringA("KikiTb: SetSite done\n");
        return S_OK;
    }

    HRESULT InstallTAP() {
        if (g_installed.exchange(true)) return S_OK;
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);

        const std::wstring path = OwnPath();
        const auto ixde = ResolveIxde();
        if (path.empty() || !ixde) return E_FAIL;

        // XAML в свежем explorer поднимается небыстро: при раннем запуске приложения
        // все попытки за 9 с падали с E_FAIL, и модуль оставался в проводнике без TAP.
        // Поэтому ждём до минуты и пишем коды первых неудач в лог.
        for (int attempt = 1; attempt <= 120; ++attempt) {
            const std::wstring connection = std::wstring(ConnectionPrefix) + std::to_wstring(attempt);
            // Без вложенного потока: на нём нет CoInitialize — вызов COM
            // интермитентно фейлился/зависал (v4/v5). InstallTAP-поток уже MTA.
            const HRESULT hr = ixde(connection.c_str(), GetCurrentProcessId(), nullptr,
                path.c_str(), TapSiteId, nullptr);
            if (SUCCEEDED(hr)) return S_OK;
            if (attempt <= 3 || attempt % 20 == 0) {
                char buf[96];
                sprintf_s(buf, "InstallTAP attempt %d hr=0x%08lX\\r\\n", attempt, static_cast<unsigned long>(hr));
                if (HANDLE h = CreateFileW(LR"(C:\KikiShell\inject.log)", FILE_APPEND_DATA,
                        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    h != INVALID_HANDLE_VALUE) {
                    DWORD w = 0; WriteFile(h, buf, static_cast<DWORD>(strlen(buf)), &w, nullptr);
                    CloseHandle(h);
                }
            }
            Sleep(500);
        }
        g_installed.store(false);
        return E_FAIL;
    }

} // namespace KikiTb
// Watcher: изменения visual tree панели задач → сервис внешнего вида.
#include "visualtree.hpp"
#include "service.hpp"
#include "fromhandle.hpp"
#include "dock.hpp"
#include <windows.ui.xaml.hosting.desktopwindowxamlsource.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <thread>
#include <string_view>
#include <unordered_set>
#include <vector>

using namespace winrt::Windows::UI::Xaml;
using namespace winrt::Windows::UI::Xaml::Hosting;

namespace {
    constexpr std::wstring_view SourceType = L"Windows.UI.Xaml.Hosting.DesktopWindowXamlSource";
    constexpr std::wstring_view FrameType = L"Taskbar.TaskbarFrame";
    constexpr std::wstring_view RectType = L"Windows.UI.Xaml.Shapes.Rectangle";
}

namespace KikiTb {

    VisualTreeWatcher::VisualTreeWatcher(
        Microsoft::WRL::ComPtr<IXamlDiagnostics> diagnostics, HANDLE readyEvent)
        : m_diagnostics(std::move(diagnostics)), m_ready(readyEvent) {
        // Запускаем advise в теле конструктора (this доступен).
        VisualTreeWatcher* self = this;
        std::thread([self] {
            Microsoft::WRL::ComPtr<IVisualTreeService3> service;
            HRESULT hr = self->m_diagnostics.As(&service);
            if (SUCCEEDED(hr)) {
                hr = service->AdviseVisualTreeChange(self);
            }
            // K-03: готово = подписка на дерево состоялась; иначе инжектор честно оттаймаутится.
            if (self->m_ready && SUCCEEDED(hr)) {
                SetEvent(self->m_ready);
            } else if (self->m_ready) {
                HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h != INVALID_HANDLE_VALUE) {
                    char buf[96];
                    sprintf_s(buf, "VisualTreeWatcher: advise failed hr=0x%08lX, ready NOT signaled\r\n",
                        static_cast<unsigned long>(hr));
                    DWORD w = 0; WriteFile(h, buf, static_cast<DWORD>(strlen(buf)), &w, nullptr);
                    CloseHandle(h);
                }
            }
        }).detach();
    }

    bool VisualTreeWatcher::FindAncestor(
        InstanceHandle start, const wchar_t* name, InstanceHandle* found) {
        winrt::Windows::UI::Xaml::FrameworkElement element = nullptr;
        try {
            element = FromHandle<winrt::Windows::UI::Xaml::FrameworkElement>(m_diagnostics.Get(), start);
        } catch (...) {
            HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h != INVALID_HANDLE_VALUE) {
                char buf[128];
                sprintf_s(buf, "FindAncestor: FromHandle failed for start=%llu\r\n", (unsigned long long)start);
                DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                CloseHandle(h);
            }
            return false;
        }
        if (!element) return false;
        int depth = 0;
        while (element && depth < 20) {
            try {
                auto elemName = element.Name();
                std::wstring n(elemName.begin(), elemName.end());
                // Log depth and name
                {
                    HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) {
                        char buf[128];
                        sprintf_s(buf, "FindAncestor: depth=%d name=%ls elemName=%ls\r\n", depth, name, n.c_str());
                        DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h);
                    }
                }
                if (n == name) {
                    *found = start;
                    return true;
                }
            } catch (...) {}
            auto parent = Media::VisualTreeHelper::GetParent(element).try_as<FrameworkElement>();
            if (!parent) {
                HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h != INVALID_HANDLE_VALUE) {
                    char buf[128];
                    sprintf_s(buf, "FindAncestor: no parent at depth=%d, name=%ls\r\n", depth, name);
                    DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(h);
                }
                return false;
            }
            try {
                start = ToHandle(m_diagnostics.Get(),
                    static_cast<::IInspectable*>(winrt::get_abi(parent)));
            } catch (...) {
                HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h != INVALID_HANDLE_VALUE) {
                    char buf[128];
                    sprintf_s(buf, "FindAncestor: ToHandle failed at depth=%d\r\n", depth);
                    DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(h);
                }
                return false;
            }
            element = parent;
            depth++;
        }
        return false;
    }

    FrameworkElement FindChildByNameHelper(
        DependencyObject const& parent, wchar_t const* name) {
        int const count = Media::VisualTreeHelper::GetChildrenCount(parent);
        for (int32_t i = 0; i < count; ++i) {
            if (auto child = Media::VisualTreeHelper::GetChild(parent, i).try_as<FrameworkElement>()) {
                if (child.Name() == name) return child;
            }
        }
        return nullptr;
    }

    HRESULT VisualTreeWatcher::OnVisualTreeChange(
        ParentChildRelation relation, VisualElement element, VisualMutationType mutation) {
        try {
            auto& service = AppearanceService::Instance();

            const std::wstring_view type(element.Type, SysStringLen(element.Type));
            if (mutation == VisualMutationType::Remove) {
                service.Unregister(element.Handle);
                m_sources.erase(element.Handle);
                if (type == L"SystemTray.SystemTrayFrame") service.UnregisterTrayStats();
                if (type == FrameType) {
                    // Dock-анимация: снять подписку с уходящего фрейма (если ещё жив).
                    try {
                        if (auto frameEl = FromHandle<FrameworkElement>(m_diagnostics.Get(), element.Handle)) {
                            auto dispatcher = frameEl.Dispatcher();
                            auto stopFn = [frameEl]() {
                                try { KikiTb::DockStop(frameEl); } catch (...) {}
                            };
                            if (dispatcher && !dispatcher.HasThreadAccess()) {
                                dispatcher.RunAsync(winrt::Windows::UI::Core::CoreDispatcherPriority::Normal, stopFn);
                            } else stopFn();
                        }
                    } catch (...) {}
                }
                return S_OK;
            }
            if (mutation != VisualMutationType::Add) return S_OK;

        if (KikiTb::LogEnabled()) {
            HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h != INVALID_HANDLE_VALUE) {
                char buf[256];
                std::string t(type.begin(), type.end());
                sprintf_s(buf, "OnVisualTreeChange: type=%s mutation=%d\r\n", t.c_str(), (int)mutation);
                DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                CloseHandle(h);
            }
        }

            if (type == SourceType) {
                m_sources.insert(element.Handle);
                return S_OK;
            }

            if (type == L"SystemTray.SystemTrayFrame") {
                FrameworkElement stf = nullptr;
                try { stf = FromHandle<FrameworkElement>(m_diagnostics.Get(), element.Handle); }
                catch (...) {
                    KikiTb::StatsLog("STF: FromHandle threw");
                    return S_OK;
                }
                if (!stf) { KikiTb::StatsLog("STF: FromHandle null"); return S_OK; }
                KikiTb::StatsLog("STF: dispatching register via stf dispatcher");
                auto dispatcher = stf.Dispatcher();
                auto registerFn = [stf, &service]() {
                    try {
                        service.RegisterStatsContainer(stf);
                        KikiTb::StatsLog("STF: registered frame (lazy grid search)");
                    } catch (...) { KikiTb::StatsException("STF register"); }
                };
                if (dispatcher && !dispatcher.HasThreadAccess()) {
                    try { dispatcher.RunAsync(winrt::Windows::UI::Core::CoreDispatcherPriority::Normal, registerFn); }
                    catch (...) { KikiTb::StatsException("STF dispatch"); }
                } else {
                    registerFn();
                }
                return S_OK;
            }

            if (type == FrameType) {
                UIElement frame = nullptr;
                try {
                    frame = FromHandle<UIElement>(m_diagnostics.Get(), element.Handle);
                } catch (...) { return S_OK; }
                if (!frame) return S_OK;
                auto xamlRoot = frame.XamlRoot();
                if (!xamlRoot) return S_OK;
                const auto root = xamlRoot.Content();

                // Снапшот: DockStart ниже может реентерабельно менять m_sources, итератор по нему инвалидировался.
                std::vector<InstanceHandle> sources(m_sources.begin(), m_sources.end());
                for (auto handle : sources) {
                    DesktopWindowXamlSource source = nullptr;
                    try {
                        source = FromHandle<DesktopWindowXamlSource>(m_diagnostics.Get(), handle);
                    } catch (...) { continue; }
                    UIElement content = nullptr;
                    try { content = source.Content(); }
                    catch (const winrt::hresult_wrong_thread&) { continue; }
                    if (content == root) {
                        auto native = source.as<IDesktopWindowXamlSourceNative>();
                        HWND window = nullptr;
                        native->get_WindowHandle(&window);
                        service.RegisterTaskbar(element.Handle, window);
                        if (auto frameEl = frame.try_as<winrt::Windows::UI::Xaml::FrameworkElement>()) {
                            service.RegisterStatsAnchor(element.Handle, frameEl);
                            // DockStart трогает XAML-объекты (подписка событий) — только с UI-потока фрейма.
                            auto dispatcher = frameEl.Dispatcher();
                            auto startFn = [frameEl]() {
                                try { KikiTb::DockStart(frameEl); } catch (...) {}
                            };
                            if (dispatcher && !dispatcher.HasThreadAccess()) {
                                try { dispatcher.RunAsync(winrt::Windows::UI::Core::CoreDispatcherPriority::Normal, startFn); }
                                catch (...) {}
                            } else startFn();
                        }
                        m_sources.erase(handle);
                        break;
                    }
                }
                return S_OK;
            }

            if (type == RectType) {
                const std::wstring_view name(element.Name, SysStringLen(element.Name));
                    const bool fill = name == L"BackgroundFill";
                    if (!fill && name != L"BackgroundStroke") return S_OK;
                    // Log relation.Parent
                    {
                        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                        if (h != INVALID_HANDLE_VALUE) {
                            char buf[128];
                            sprintf_s(buf, "RectType: relation.Parent=%llu element.Handle=%llu\r\n",
                                (unsigned long long)relation.Parent, (unsigned long long)element.Handle);
                            DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                            CloseHandle(h);
                        }
                    }
                // Логируем parent name (без GetType).
                {
                    HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) {
                        char buf[256];
                        std::string parentName = "null";
                        try {
                            auto parentEl = FromHandle<FrameworkElement>(m_diagnostics.Get(), relation.Parent);
                            if (parentEl) {
                                auto n = parentEl.Name();
                                parentName = std::string(n.begin(), n.end());
                            }
                        } catch (...) {}
                        sprintf_s(buf, "RectType: name=%ls parentName=%s\r\n",
                            name.data(), parentName.c_str());
                        DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h);
                    }
                }
                // Лог start handle.
                {
                    HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) {
                        char buf[128];
                        sprintf_s(buf, "RectType: start=%llu relation.Parent=%llu\r\n",
                            (unsigned long long)element.Handle, (unsigned long long)relation.Parent);
                        DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h);
                    }
                }
                InstanceHandle frame = 0;
                if (!FindAncestor(relation.Parent, L"TaskbarFrame", &frame)) {
                    HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) {
                        char buf[128];
                        sprintf_s(buf, "RectType: FindAncestor failed for %ls\r\n", name.data());
                        DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h);
                    }
                    return S_OK;
                }
                if (fill) service.RegisterBackground(frame, element.Handle);
                else service.RegisterBorder(frame, element.Handle);
                HANDLE h2 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h2 != INVALID_HANDLE_VALUE) {
                    char buf[128];
                    sprintf_s(buf, "RectType: registered %ls frame=%llu\r\n", name.data(), (unsigned long long)frame);
                    DWORD w = 0; WriteFile(h2, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(h2);
                }
            }
            return S_OK;
        } catch (...) {
            return winrt::to_hresult();
        }
    }
}

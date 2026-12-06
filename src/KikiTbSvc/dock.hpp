#pragma once
#include <winrt/Windows.UI.Xaml.h>
#include <atomic>
#include <cstdint>

// Перенос Windhawk-мода taskbar-dock-animation-plus (incconutwo; оригинал Ph0en1x-dev,
// MIT-семейные условия автора — кредит в THIRD_PARTY_NOTICES). Логика портирована,
// код не копируется 1:1: вместо detours-хуков на TaskbarFrame::OnPointerMoved/Exited
// подписываемся на те же события через XAML API (мы живём в UI-потоке панели через TAP).
namespace KikiTb {

    // Настройки из Stats-MMF (Local\KikiTbStats2, magic 'KTB4', int32[24]).
    struct DockSettings {
        bool enabled = false;
        int animationType = 0;      // 0 косинус, 1 линейная, 2 экспонента
        double maxScale = 1.20;     // доля (120% -> 1.20)
        double effectRadius = 75.0; // px
        double spacingFactor = 0.50;// доля
        int bounceDelay = 500;      // мс
        double focusDuration = 150.0; // мс
        bool disableVerticalBounce = false;
        bool disableBounce = false;
        double lerpSpeed = 60.0;
        bool labelsMode = false;
        int excludeSystemMode = 0;  // 0 всё, 1 без Start, 2 только приложения

        static DockSettings FromInts(int32_t const* s);
        bool Same(DockSettings const& o) const;
    };

    // Вызывается с UI-потока панели при регистрации Taskbar.TaskbarFrame.
    void DockStart(winrt::Windows::UI::Xaml::FrameworkElement const& frame);
    // Вызывается при unregister/remove frame (UI-поток панели).
    void DockStop(winrt::Windows::UI::Xaml::FrameworkElement const& frame);
    // Полная зачистка при выгрузке DLL (без гарантии потока).
    void DockShutdownAll();

} // namespace KikiTb

#pragma once
#include <xamlOM.h>
#include <windows.h>
#undef GetCurrentTime
#include <wrl/client.h>
#include <atomic>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Animation.h>
#include <winrt/Windows.UI.Core.h>
#include <memory>
#include <mutex>
#include <thread>
#include <unordered_map>
#include <vector>

namespace KikiTb {

    struct TaskbarState {
        winrt::Windows::UI::Xaml::Shapes::Rectangle background{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush originalFill{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush appliedBrush{ nullptr };
        winrt::Windows::UI::Core::CoreDispatcher dispatcher{ nullptr };
        bool hasOriginal = false;
        int64_t fillChangedToken = 0;
    };

    // Снимок показателей из MMF (Local\\KikiTbStats2, 12 int32, магия 'KTB3').
    struct StatsSample {
        int cpu = -1, ram = -1, gpu = -1;      // %
        int vram = -1;                          // %
        int down = -1, up = -1;                 // КБ/с
        int metric = 0;                         // 0 RAM, 1 CPU, 2 GPU
        int blur = 1;                           // размытие карточки
        int opacity = 78;                       // плотность подложки, %
        int position = 0;                         // 0 после Wi-Fi, 1 перед языком, 2 у часов, 3 в конце
        bool Same(StatsSample const& o) const {
            return cpu == o.cpu && ram == o.ram && gpu == o.gpu && vram == o.vram &&
                down == o.down && up == o.up && metric == o.metric &&
                blur == o.blur && opacity == o.opacity && position == o.position;
        }
    };

    // Резидентные статы панели: XAML-визуал живёт на owner UI thread панели.
    struct StatsVisualState {
        std::atomic<bool> retired{ false };

        // Устанавливаются при регистрации, затем не меняются.
        winrt::Windows::UI::Xaml::FrameworkElement frame{ nullptr };
        winrt::Windows::UI::Core::CoreDispatcher dispatcher{ nullptr };

        // Дальше доступ только с owner UI thread.
        winrt::Windows::UI::Xaml::Controls::Panel grid{ nullptr };
        winrt::Windows::UI::Xaml::Controls::Panel box{ nullptr };
        winrt::Windows::UI::Xaml::Shapes::Path arc{ nullptr };
        winrt::Windows::UI::Xaml::Controls::TextBlock text{ nullptr };
        winrt::Windows::UI::Xaml::Controls::Primitives::Popup popup{ nullptr };
        winrt::Windows::UI::Xaml::Controls::Border card{ nullptr };
        winrt::Windows::UI::Xaml::Media::TranslateTransform cardShift{ nullptr };
        winrt::Windows::UI::Xaml::Shapes::Path cardArc{ nullptr };
        winrt::Windows::UI::Xaml::Controls::TextBlock cardNum{ nullptr };
        winrt::Windows::UI::Xaml::Controls::TextBlock cardCpu{ nullptr }, cardGpu{ nullptr }, cardVram{ nullptr };
        winrt::Windows::UI::Xaml::Controls::TextBlock cardDown{ nullptr }, cardUp{ nullptr };
        winrt::Windows::UI::Xaml::Controls::TextBlock cardCaption{ nullptr };
        winrt::Windows::UI::Xaml::Media::SolidColorBrush cardArcBrush{ nullptr }, cardCpuBrush{ nullptr },
            cardGpuBrush{ nullptr }, cardVramBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::SolidColorBrush cardBackground{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush cardBlurBrush{ nullptr };
        double cardBlurOpacity = -1.0;
        int cardBlurRadius = -1;
        winrt::Windows::UI::Xaml::Media::Brush cardBorderBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush cardTextBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush cardMutedBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush cardLineBrush{ nullptr };
        winrt::Windows::UI::Xaml::DispatcherTimer cardTimer{ nullptr };
        winrt::Windows::UI::Xaml::Media::Animation::Storyboard cardStory{ nullptr };
        bool cardBuilt = false;
        bool cardClosing = false;
        bool light = false;
        StatsSample last;
        ULONGLONG cardAnimStart = 0;
        int cardAnimValue = 0;

        // Кеш layout-участия и значений (не пересоздавать на каждом тике).
        winrt::Windows::UI::Xaml::Controls::Panel container{ nullptr };
        int columnIndex = -1;
        int positionChecks = 0;
        int positionSeen = -1;
        winrt::Windows::UI::Xaml::Media::Brush arcBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush trackBrush{ nullptr };
        winrt::Windows::UI::Xaml::Media::Brush textBrush{ nullptr };

        // Hover без XAML-событий: курсор в resident-потоке, позиция с UI thread.
        HWND taskbarWindow = nullptr;
        std::atomic<int> screenX{ -1000000 };
        std::atomic<int> screenY{ -1000000 };
        std::atomic<int> screenW{ 0 };
        std::atomic<int> screenH{ 0 };
        bool islandKnown = false;
        bool islandFallback = false;
        int islandChecks = 0;
        int islandX = 0, islandY = 0;
    };

    class AppearanceService {
        struct Entry {
            HWND window = nullptr;
            std::shared_ptr<TaskbarState> background;
            std::shared_ptr<TaskbarState> border;
            std::shared_ptr<StatsVisualState> stats;
        };

    public:
        static AppearanceService& Instance();

        void RegisterTaskbar(InstanceHandle frameHandle, HWND window);
        void RegisterBackground(InstanceHandle frameHandle, InstanceHandle rectangle);
        void RegisterBorder(InstanceHandle frameHandle, InstanceHandle rectangle);
        void Unregister(InstanceHandle handle);
        void UnregisterTrayStats();

        void StartServer();
        void SetDiagnostics(Microsoft::WRL::ComPtr<IXamlDiagnostics> diagnostics);
        void ShutdownNoJoin();

        int ApplyAll(int brush, int color);
        void RestoreAll();
        void SetBorderVisibility(bool visible);
        int ApplyBlur(float blurAmount, int color);
        int ApplyStats(int on, StatsSample const& sample);
        void RegisterStatsAnchor(InstanceHandle handle,
            winrt::Windows::UI::Xaml::FrameworkElement const& element);
        void RegisterStatsContainer(winrt::Windows::UI::Xaml::FrameworkElement const& element);
        void RecoverTrayStats();
        std::shared_ptr<StatsVisualState> TrayStats() { return m_trayStats; }

        std::mutex m_mutex;
        std::unordered_map<InstanceHandle, Entry> m_taskbars;
        Microsoft::WRL::ComPtr<IXamlDiagnostics> m_diagnostics;
        bool m_serverStarted = false;

    private:
        void StatsThreadLoop(HANDLE stopEvent);
        bool StartStatsThread();
        void StopStatsThread();
        std::mutex m_statsControl;
        HANDLE m_statsStop = nullptr;
        std::thread m_statsThread;
        std::shared_ptr<StatsVisualState> m_trayStats;
    };

    // Общий логгер натива: сырой строковый путь, таймстамп, pid/tid.
    bool LogEnabled() noexcept;
    void StatsLog(char const* format, ...) noexcept;
    void StatsException(char const* stage) noexcept;
}

#include "service.hpp"
#include "dock.hpp"
#include "guids.h"
#include "XamlBlurBrush.h"
#include "fromhandle.hpp"
#include <windows.ui.xaml.hosting.desktopwindowxamlsource.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Xaml.h>
#include <functional>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.Xaml.Controls.Primitives.h>
#include <winrt/Windows.UI.Text.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <cstdarg>
#include <algorithm>
#include <cmath>
#include <atomic>
#include <winrt/Windows.UI.Xaml.Automation.Peers.h>
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Media.Animation.h>
#include <winrt/Windows.UI.Xaml.Hosting.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <winreg.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.Foundation.h>

using namespace winrt::Windows::UI::Xaml;
using namespace winrt::Windows::UI::Xaml::Media;
using namespace winrt::Windows::UI::Core;

namespace KikiTb {
    void KikiTb::StatsLog(char const* format, ...) noexcept;
    void KikiTb::StatsException(char const* stage) noexcept;
}

namespace {

    // Re-applies our brush whenever the system overwrites Fill (TTB scheme:
    // RegisterPropertyChangedCallback on Shape::FillProperty). Also captures the
    // original fill if the system sets it before our first apply.
    void AttachFillGuard(std::shared_ptr<KikiTb::TaskbarState> const& state) {
        if (!state->background) return;
        std::weak_ptr<KikiTb::TaskbarState> weak = state;
        state->fillChangedToken = state->background.RegisterPropertyChangedCallback(
            winrt::Windows::UI::Xaml::Shapes::Shape::FillProperty(),
            [weak](winrt::Windows::UI::Xaml::DependencyObject const&,
                winrt::Windows::UI::Xaml::DependencyProperty const&) {
                auto s = weak.lock();
                if (!s || !s->background) return;
                try {
                    auto cur = s->background.Fill();
                    if (s->appliedBrush) {
                        if (!(cur == s->appliedBrush)) s->background.Fill(s->appliedBrush);
                    } else if (!s->hasOriginal && cur) {
                        s->originalFill = cur;
                        s->hasOriginal = true;
                    }
                } catch (...) {}
            });
    }

    void DetachFillGuard(std::shared_ptr<KikiTb::TaskbarState> const& state) {
        if (state && state->background && state->fillChangedToken) {
            state->background.UnregisterPropertyChangedCallback(
                winrt::Windows::UI::Xaml::Shapes::Shape::FillProperty(), state->fillChangedToken);
            state->fillChangedToken = 0;
        }
    }

    winrt::Windows::UI::Color ColorFromAbgr(int abgr) {
        winrt::Windows::UI::Color color;
        color.A = static_cast<uint8_t>((abgr >> 24) & 0xFF);
        color.B = static_cast<uint8_t>((abgr >> 16) & 0xFF);
        color.G = static_cast<uint8_t>((abgr >> 8) & 0xFF);
        color.R = static_cast<uint8_t>(abgr & 0xFF);
        return color;
    }

    Brush MakeBrush(int kind, int abgr) {
        const auto tint = ColorFromAbgr(abgr);
        if (kind == 1) {
            AcrylicBrush acrylic;
            acrylic.BackgroundSource(AcrylicBackgroundSource::Backdrop);
            acrylic.TintColor(tint);
            return std::move(acrylic);
        }
        SolidColorBrush solid;
        solid.Color(tint);
        return std::move(solid);
    }

    // ==== Stats helpers (owner UI thread) ====

    void ShowStatsCard(std::shared_ptr<KikiTb::StatsVisualState> const& state, bool show);

    void ClearStatsVisual(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        try {
            if (state->cardStory) { state->cardStory.Stop(); state->cardStory = nullptr; }
            if (state->popup) state->popup.IsOpen(false);
        } catch (...) {}
        if (state->grid && state->box) {
            uint32_t index{};
            auto children = state->grid.Children();
            if (children.IndexOf(state->box, index)) {
                children.RemoveAt(index);
            }
        }
        state->popup = nullptr;
        state->text = nullptr;
        state->arc = nullptr;
        state->box = nullptr;
        state->grid = nullptr;
        state->columnIndex = -1;
        state->arcBrush = nullptr;
        state->last = KikiTb::StatsSample{};
    }

    winrt::Windows::UI::Xaml::Controls::Grid FindRootGrid(
        winrt::Windows::UI::Xaml::DependencyObject const& node,
        int depth = 0) {
        using namespace winrt::Windows::UI::Xaml;
        if (!node || depth > 16) return nullptr;
        if (auto grid = node.try_as<Controls::Grid>()) {
            if (grid.Name() == L"RootGrid") return grid;
        }
        int const count = Media::VisualTreeHelper::GetChildrenCount(node);
        for (int i = 0; i < count; ++i) {
            auto found = FindRootGrid(Media::VisualTreeHelper::GetChild(node, i), depth + 1);
            if (found) return found;
        }
        return nullptr;
    }

    winrt::Windows::UI::Xaml::FrameworkElement FindChildByName(
        winrt::Windows::UI::Xaml::DependencyObject const& parent,
        wchar_t const* name) {
        using namespace winrt::Windows::UI::Xaml;
        int const count = Media::VisualTreeHelper::GetChildrenCount(parent);
        for (int32_t i = 0; i < count; ++i) {
            if (auto child = Media::VisualTreeHelper::GetChild(parent, i).try_as<FrameworkElement>()) {
                if (child.Name() == name) return child;
            }
        }
        return nullptr;
    }

    template <typename Fn>
    bool EnumChildElements(winrt::Windows::UI::Xaml::DependencyObject const& parent, Fn const& fn) {
        using namespace winrt::Windows::UI::Xaml;
        int const count = Media::VisualTreeHelper::GetChildrenCount(parent);
        for (int32_t i = 0; i < count; ++i) {
            auto child = Media::VisualTreeHelper::GetChild(parent, i);
            if (fn(child.try_as<FrameworkElement>())) return true;
        }
        return false;
    }

    // Путь 25H2 (как в tray-tweaks): TaskbarFrame → RootGrid → TaskbarFrameRepeater
    // → Taskbar.TaskbarExtensionElement.Content → SystemTray.SystemTrayFrame
    // → SystemTrayFrameGrid.
    winrt::Windows::UI::Xaml::Controls::Panel FindTrayFrameGrid(
        winrt::Windows::UI::Xaml::FrameworkElement const& frame,
        std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        using namespace winrt::Windows::UI::Xaml;
        if (winrt::get_class_name(frame) != L"Taskbar.TaskbarFrame") {
            // Fallback: поиск по классу от фрейма.
            std::function<DependencyObject(DependencyObject const&, int)> byClass =
                [&](DependencyObject const& node, int depth) -> DependencyObject {
                if (!node || depth > 24) return nullptr;
                if (winrt::get_class_name(node) == L"SystemTray.SystemTrayFrame") return node;
                int const count = Media::VisualTreeHelper::GetChildrenCount(node);
                for (int32_t i = 0; i < count; ++i) {
                    auto found = byClass(Media::VisualTreeHelper::GetChild(node, i), depth + 1);
                    if (found) return found;
                }
                return nullptr;
            };
            auto stf = byClass(frame, 0);
            return stf ? FindChildByName(stf, L"SystemTrayFrameGrid").try_as<Controls::Panel>() : nullptr;
        }
        auto root = FindChildByName(frame, L"RootGrid");
        if (!root) { KikiTb::StatsLog("tray resolve: RootGrid not found"); return nullptr; }
        auto repeater = FindChildByName(root, L"TaskbarFrameRepeater");
        if (!repeater) { KikiTb::StatsLog("tray resolve: TaskbarFrameRepeater not found"); return nullptr; }
        Controls::Panel stfGrid = nullptr;
        EnumChildElements(repeater, [&](FrameworkElement const& item) {
            if (winrt::get_class_name(item) != L"Taskbar.TaskbarExtensionElement") return false;
            Controls::ContentControl cc = nullptr;
            try { cc = item.try_as<Controls::ContentControl>(); } catch (...) { return false; }
            auto content = cc ? cc.Content().try_as<FrameworkElement>() : nullptr;
            if (content && winrt::get_class_name(content) == L"SystemTray.SystemTrayFrame") {
                stfGrid = FindChildByName(content, L"SystemTrayFrameGrid").try_as<Controls::Panel>();
                if (!stfGrid) stfGrid = content.try_as<Controls::Panel>();
                return true;
            }
            return false;
        });
        if (!stfGrid) KikiTb::StatsLog("tray resolve: SystemTrayFrameGrid not found");
        return stfGrid;
    }

    winrt::Windows::UI::Xaml::Controls::Panel FindStatsContainer(
        std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        using namespace winrt::Windows::UI::Xaml;
        // 1. Кеш: контейнер ещё в дереве?
        if (state->container) {
            auto parent = Media::VisualTreeHelper::GetParent(state->container);
            if (parent) return state->container;
            state->container = nullptr;
            state->box = nullptr; state->arc = nullptr; state->text = nullptr;
            state->last = KikiTb::StatsSample{};
        }
        // 2. SystemTray.SystemTrayFrame: ApplyTemplate + SystemTrayFrameGrid.
        if (winrt::get_class_name(state->frame) == L"SystemTray.SystemTrayFrame") {
            // SystemTrayFrame раскрывается при первом layout. Перечисляем
            // прямых детей и берём любой Grid (это SystemTrayFrameGrid).
            int const count = Media::VisualTreeHelper::GetChildrenCount(state->frame);
            for (int32_t i = 0; i < count; ++i) {
                if (auto child = Media::VisualTreeHelper::GetChild(state->frame, i).try_as<Controls::Panel>()) {
                    state->container = child;
                    KikiTb::StatsLog("stats container: SystemTrayFrame inner Panel children=%u",
                        child.Children().Size());
                    return child;
                }
            }
            // Диагностика: логировать классы детей SystemTrayFrame (один раз из 20).
            static int stfDiagCount = 0;
            if (stfDiagCount < 5) {
                ++stfDiagCount;
                int const childCount = Media::VisualTreeHelper::GetChildrenCount(state->frame);
                KikiTb::StatsLog("STF children=%d", childCount);
                for (int32_t i = 0; i < childCount; ++i) {
                    auto child = Media::VisualTreeHelper::GetChild(state->frame, i);
                    auto cls = winrt::get_class_name(child);
                    auto fe = child.try_as<FrameworkElement>();
                    std::string cs = winrt::to_string(cls);
                    std::string ns = fe ? winrt::to_string(fe.Name()) : "(no name)";
                    KikiTb::StatsLog("  STF child[%d]: %s name=%s", i, cs.c_str(), ns.c_str());
                    // Внучки
                    int const gc = Media::VisualTreeHelper::GetChildrenCount(child);
                    for (int32_t j = 0; j < gc && j < 5; ++j) {
                        auto gc_child = Media::VisualTreeHelper::GetChild(child, j);
                        auto gc_cls = winrt::get_class_name(gc_child);
                        std::string gcs = winrt::to_string(gc_cls);
                        KikiTb::StatsLog("    STF grandchild[%d]: %s", j, gcs.c_str());
                    }
                }
            }
            KikiTb::StatsLog("stats container: SystemTrayFrame no inner Panel yet, retry next tick");
            return nullptr;
        }
        // 3. TaskbarFrame (не трей): fallback RootGrid overlay (per-taskbar stats).
        if (auto root = FindRootGrid(state->frame)) {
            state->container = root;
            return root;
        }
        return state->frame.try_as<Controls::Panel>();
    }

    // Кольцо трея: 36 DIP из 48 высоты панели, чтобы проценты читались.
    constexpr double kRingSize = 36.0;
    constexpr double kRingPen = 5.0;
    constexpr double kRingFont = 11.5;

    // Дуга от 110° по часовой на value% от 320° (зазор 40° ровно вниз).
    Media::PathGeometry RingGeometry(int value) {
        constexpr double pi = 3.14159265358979323846;
        constexpr double center = kRingSize / 2.0;
        constexpr double radius = center - kRingPen / 2.0 - 0.1;

        double const start = 110.0 * pi / 180.0;
        double const sweep = std::clamp(value, 0, 100) * 320.0 / 100.0;
        double const end = (110.0 + sweep) * pi / 180.0;

        Media::PathFigure figure;
        figure.StartPoint({
            static_cast<float>(center + radius * std::cos(start)),
            static_cast<float>(center + radius * std::sin(start)) });
        figure.IsClosed(false);
        figure.IsFilled(false);

        Media::ArcSegment segment;
        segment.Point({
            static_cast<float>(center + radius * std::cos(end)),
            static_cast<float>(center + radius * std::sin(end)) });
        segment.Size({ static_cast<float>(radius), static_cast<float>(radius) });
        segment.IsLargeArc(sweep > 180.0);
        segment.SweepDirection(Media::SweepDirection::Clockwise);
        figure.Segments().Append(segment);

        Media::PathGeometry geometry;
        geometry.Figures().Append(figure);
        return geometry;
    }

    // Есть ли в поддереве элемент класса, содержащего needle.
    bool SubtreeHasClass(DependencyObject const& node, wchar_t const* needle, int depth = 0) {
        if (!node || depth > 6) return false;
        if (std::wstring_view(winrt::get_class_name(node)).find(needle) != std::wstring_view::npos) return true;
        int const count = Media::VisualTreeHelper::GetChildrenCount(node);
        for (int32_t i = 0; i < count; ++i) {
            if (SubtreeHasClass(Media::VisualTreeHelper::GetChild(node, i), needle, depth + 1)) return true;
        }
        return false;
    }

    // Индекс вставки в SystemTrayFrameGrid: сразу после wi-fi, перед звуком.
    // Стопки опознаём по содержимому (классы потомков), а не по позиции:
    // состав и порядок трея меняются.
    // Индекс вставки в SystemTrayFrameGrid: сразу после wi-fi, перед звуком.
    // Стопки опознаём по содержимому (классы потомков), а не по позиции:
    // состав и порядок трея меняются.
    void LogSubtree(DependencyObject const& node, int depth, int index) {
        if (!node || depth > 4) return;
        KikiTb::StatsLog("    subtree d=%d i=%d %s", depth, index,
            winrt::to_string(winrt::get_class_name(node)).c_str());
        int const count = Media::VisualTreeHelper::GetChildrenCount(node);
        for (int32_t i = 0; i < count && i < 6; ++i) {
            LogSubtree(Media::VisualTreeHelper::GetChild(node, i), depth + 1, i);
        }
    }

    uint32_t TrayInsertIndex(Controls::Panel const& grid, int position, DependencyObject const& skip) {
        auto children = grid.Children();
        uint32_t const count = children.Size();
        int32_t sound = -1, network = -1, clock = -1, firstOmni = -1;
        static int diag = 0;
        bool const verbose = diag < 2;
        // Индексы считаются без самого кольца: иначе цель «перед OmniButton» сдвигается
        // вместе с ним, и кольцо бесконечно прыгает туда-сюда.
        int32_t ringFree = -1;
        for (uint32_t i = 0; i < count; ++i) {
            auto child = children.GetAt(i);
            if (verbose) {
                KikiTb::StatsLog("tray[%u] %s", i, winrt::to_string(winrt::get_class_name(child)).c_str());
                LogSubtree(child, 1, static_cast<int>(i));
            }
            if (child == skip) continue;
            ++ringFree;
            // hstring-владелец: view на буфер временного объекта переживал бы его смерть (UB).
            winrt::hstring const nameOwned = winrt::get_class_name(child);
            std::wstring_view const name(nameOwned);
            if (firstOmni < 0 && name.find(L"OmniButton") != std::wstring_view::npos) {
                firstOmni = ringFree;
                LogSubtree(child, 1, ringFree);
            }
            if (sound < 0 && SubtreeHasClass(child, L"Volume")) sound = ringFree;
            if (network < 0 && SubtreeHasClass(child, L"Network")) network = ringFree;
            if (clock < 0 && SubtreeHasClass(child, L"Clock")) clock = ringFree;
        }
        if (verbose) {
            ++diag;
            KikiTb::StatsLog("tray resolve sound=%d network=%d clock=%d firstOmni=%d count=%u",
                sound, network, clock, firstOmni, static_cast<uint32_t>(ringFree + 1));
        }
        // Позиция по выбору пользователя. 25H2: сеть и звук-батарея — два
        // OmniButton подряд, перед ними стопка языка, в конце — стопка часов.
        int32_t target = -1;
        switch (position) {
        case 1: target = firstOmni - 2; break;                 // перед языком
        case 2: target = clock > 0 ? clock : ringFree; break;
        case 3: return static_cast<uint32_t>(ringFree + 1);    // в конце
        default:                                                // после Wi-Fi
            if (sound > 0) target = sound;
            else if (network >= 0) target = network + 1;
            else if (firstOmni >= 0) target = firstOmni;
            break;
        }
        if (target < 0) target = 0;
        return static_cast<uint32_t>(target);
    }

    bool EnsureStatsVisual(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        using namespace winrt::Windows::UI;
        using namespace winrt::Windows::UI::Xaml;

        if (state->box) {
            if (Media::VisualTreeHelper::GetParent(state->box) == state->grid) {
                // Трей заполняется после вставки: первые секунды держим кольцо
                // перед звуком, потом дерево больше не обходим.
                bool const movedSetting = state->positionSeen != state->last.position;
                if (state->positionChecks >= 12 && !movedSetting) return true;
                ++state->positionChecks;
                state->positionSeen = state->last.position;
                uint32_t current{};
                auto children = state->grid.Children();
                uint32_t const wanted = TrayInsertIndex(state->grid, state->last.position, state->box);
                if (children.IndexOf(state->box, current) && current != wanted) {
                    children.RemoveAt(current);
                    // Цель посчитана без кольца: после удаления вставляем ровно в неё.
                    uint32_t insertAt = wanted;
                    if (insertAt > children.Size()) insertAt = children.Size();
                    children.InsertAt(insertAt, state->box);
                    KikiTb::StatsLog("stats moved %u -> %u", current, wanted);
                }
                return true;
            }
            ClearStatsVisual(state);
        }

        auto grid = FindStatsContainer(state);
        if (!grid) {
            KikiTb::StatsLog("stats container not found");
            return false;
        }

        Controls::Grid box;
        box.Width(kRingSize);
        box.Height(kRingSize);
        box.Margin({ 2, 0, 2, 0 });
        box.HorizontalAlignment(HorizontalAlignment::Center);
        box.VerticalAlignment(VerticalAlignment::Center);

        // Без диск-подложки: цвет текста и дорожки следует теме приложений.
        bool light = false;
        DWORD value = 0, size = sizeof(value);
        if (RegGetValueW(HKEY_CURRENT_USER,
                LR"(Software\Microsoft\Windows\CurrentVersion\Themes\Personalize)",
                L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &value, &size) == ERROR_SUCCESS) {
            light = value != 0;
        }
        auto trackBrush = Media::SolidColorBrush(light ? Color{ 255, 0, 0, 0 } : Color{ 255, 255, 255, 255 });
        trackBrush.Opacity(light ? 0.28 : 0.22);
        auto textBrush = Media::SolidColorBrush(light ? Colors::Black() : Colors::White());

        // Дорожка: то же кольцо минус зазор 40° вниз, что и у значка KikiMon.
        Shapes::Path track;
        track.Width(kRingSize);
        track.Height(kRingSize);
        track.Stretch(Media::Stretch::None);
        track.StrokeThickness(kRingPen);
        track.StrokeStartLineCap(winrt::Windows::UI::Xaml::Media::PenLineCap::Round);
        track.StrokeEndLineCap(winrt::Windows::UI::Xaml::Media::PenLineCap::Round);
        track.Data(RingGeometry(100));
        track.Stroke(trackBrush);
        track.IsHitTestVisible(false);
        box.Children().Append(track);

        Shapes::Path arc;
        arc.Width(kRingSize);
        arc.Height(kRingSize);
        arc.Stretch(Media::Stretch::None);
        arc.StrokeThickness(kRingPen);
        arc.StrokeStartLineCap(winrt::Windows::UI::Xaml::Media::PenLineCap::Round);
        arc.StrokeEndLineCap(winrt::Windows::UI::Xaml::Media::PenLineCap::Round);
        arc.IsHitTestVisible(false);
        box.Children().Append(arc);

        auto arcBrush = Media::SolidColorBrush(Color{ 255, 69, 196, 120 });

        Controls::TextBlock text;
        text.Foreground(textBrush);
        text.FontSize(kRingFont);
        text.FontWeight(winrt::Windows::UI::Text::FontWeights::Bold());
        text.HorizontalAlignment(HorizontalAlignment::Center);
        text.VerticalAlignment(VerticalAlignment::Center);
        text.IsHitTestVisible(false);
        box.Children().Append(text);

        // Hover отслеживает резидентный поток по курсору: события острова не доходят.

        Controls::Primitives::Popup popup;
        popup.IsLightDismissEnabled(false);
        popup.ShouldConstrainToRootBounds(false);
        popup.IsHitTestVisible(false);
        if (auto root = box.XamlRoot()) popup.XamlRoot(root);

        state->columnIndex = 0;
        state->grid = grid;
        state->box = box;
        state->arc = arc;
        state->text = text;
        state->arcBrush = arcBrush;
        state->trackBrush = trackBrush;
        state->textBrush = textBrush;
        state->light = light;
        state->popup = popup;
        state->cardBuilt = false;

        uint32_t const at = TrayInsertIndex(grid, state->last.position, state->box);
        try {
            grid.Children().InsertAt(at, box);
        } catch (...) {
            ClearStatsVisual(state);
            throw;
        }

        KikiTb::StatsLog("stats inserted into StackPanel at=%u children=%u size=%ux%u", at, grid.Children().Size(), kRingSize, kRingSize);
        return true;
    }

    // Для карточки и её помощников: типы XAML без локальных using в каждой функции.
    using namespace winrt::Windows::UI;
    using namespace winrt::Windows::UI::Xaml;
    using namespace winrt::Windows::UI::Xaml::Controls;

    // Текст вида «65 %»; недоступное значение — прочерк.
    winrt::hstring PercentText(int value) {
        if (value < 0) return L"—";
        wchar_t buf[32]{};
        swprintf_s(buf, L"%d %%", value);
        return winrt::hstring(buf);
    }

    winrt::hstring SpeedText(int value) {
        if (value < 0) return L"—";
        wchar_t buf[32]{};
        if (value >= 1024 * 1024) swprintf_s(buf, L"%d,%d ГБ/с", value / (1024 * 1024), (value % (1024 * 1024)) * 10 / (1024 * 1024));
        else if (value >= 1024) swprintf_s(buf, L"%d,%d МБ/с", value / 1024, (value % 1024) * 10 / 1024);
        else swprintf_s(buf, L"%d КБ/с", value);
        return winrt::hstring(buf);
    }

    Color LoadColor(int value, bool light) {
        bool const red = value >= 85, yellow = value >= 65 && !red;
        if (light) return red ? Color{ 255, 185, 28, 28 } : yellow ? Color{ 255, 161, 98, 7 } : Color{ 255, 21, 128, 61 };
        return red ? Color{ 255, 248, 113, 113 } : yellow ? Color{ 255, 250, 204, 21 } : Color{ 255, 74, 222, 128 };
    }

    int MetricValue(KikiTb::StatsSample const& s, int metric) {
        switch (metric) {
        case 1: return s.cpu;
        case 2: return s.gpu;
        default: return s.ram;
        }
    }

    constexpr double kCardRing = 80.0;
    constexpr double kCardPen = 8.0;

    Media::PathGeometry CardRingGeometry(int value) {
        constexpr double pi = 3.14159265358979323846;
        constexpr double center = kCardRing / 2.0;
        constexpr double radius = center - kCardPen / 2.0 - 0.2;

        double const start = 110.0 * pi / 180.0;
        double const sweep = std::clamp(value, 0, 100) * 320.0 / 100.0;
        double const end = (110.0 + sweep) * pi / 180.0;

        Media::PathFigure figure;
        figure.StartPoint({
            static_cast<float>(center + radius * std::cos(start)),
            static_cast<float>(center + radius * std::sin(start)) });
        figure.IsClosed(false);
        figure.IsFilled(false);

        Media::ArcSegment segment;
        segment.Point({
            static_cast<float>(center + radius * std::cos(end)),
            static_cast<float>(center + radius * std::sin(end)) });
        segment.Size({ static_cast<float>(radius), static_cast<float>(radius) });
        segment.IsLargeArc(sweep > 180.0);
        segment.SweepDirection(Media::SweepDirection::Clockwise);
        figure.Segments().Append(segment);

        Media::PathGeometry geometry;
        geometry.Figures().Append(figure);
        return geometry;
    }

    TextBlock MakeLineName(wchar_t const* text, std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        TextBlock block;
        block.Text(text);
        block.FontSize(12);
        block.Foreground(state->cardMutedBrush);
        block.VerticalAlignment(VerticalAlignment::Center);
        return block;
    }

    TextBlock MakeLineValue(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        TextBlock block;
        block.FontSize(13);
        block.FontWeight(winrt::Windows::UI::Text::FontWeights::SemiBold());
        block.Foreground(state->cardTextBrush);
        block.HorizontalAlignment(HorizontalAlignment::Right);
        block.VerticalAlignment(VerticalAlignment::Center);
        return block;
    }

    Grid MakeLine(TextBlock name, TextBlock value) {
        Grid row;
        row.Margin({ 0, 2, 0, 2 });
        ColumnDefinition first, second;
        second.Width(GridLengthHelper::FromValueAndType(1, GridUnitType::Star));
        row.ColumnDefinitions().Append(first);
        row.ColumnDefinitions().Append(second);
        Grid::SetColumn(value, 1);
        row.Children().Append(name);
        row.Children().Append(value);
        return row;
    }

    // Карточка: большое кольцо + CPU / GPU / видеопамять / сеть. Собирается один раз.
    void BuildStatsCard(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        using namespace winrt::Windows::UI;
        using namespace winrt::Windows::UI::Xaml;
        bool const light = state->light;

        KikiTb::StatsLog("card build: brushes");
        state->cardTextBrush = Media::SolidColorBrush(light ? Colors::Black() : Colors::White());
        state->cardMutedBrush = Media::SolidColorBrush(light ? Color{ 158, 31, 31, 31 } : Color{ 158, 255, 255, 255 });
        state->cardLineBrush = Media::SolidColorBrush(light ? Color{ 32, 0, 0, 0 } : Color{ 20, 255, 255, 255 });
        state->cardBorderBrush = Media::SolidColorBrush(light ? Color{ 20, 0, 0, 0 } : Color{ 31, 255, 255, 255 });

        state->cardBackground = Media::SolidColorBrush(light ? Colors::White() : Color{ 255, 43, 43, 43 });

        Controls::Border card;
        card.Width(208);
        card.Padding({ 16, 16, 16, 16 });
        card.CornerRadius({ 14, 14, 14, 14 });
        card.BorderThickness({ 1, 1, 1, 1 });
        card.BorderBrush(state->cardBorderBrush);

        KikiTb::StatsLog("card build: border");
        Media::TranslateTransform shift;
        state->cardShift = shift;
        card.RenderTransform(shift);

        KikiTb::StatsLog("card build: layout");
        auto layout = Controls::StackPanel();

        Grid stage;
        stage.Width(kCardRing);
        stage.Height(kCardRing);
        stage.HorizontalAlignment(HorizontalAlignment::Center);

        Shapes::Path track;
        track.Width(kCardRing);
        track.Height(kCardRing);
        track.Stretch(Media::Stretch::None);
        track.StrokeThickness(kCardPen);
        track.StrokeStartLineCap(Media::PenLineCap::Round);
        track.StrokeEndLineCap(Media::PenLineCap::Round);
        track.Data(CardRingGeometry(100));
        track.Stroke(Media::SolidColorBrush(light ? Color{ 31, 0, 0, 0 } : Color{ 41, 255, 255, 255 }));
        stage.Children().Append(track);

        Shapes::Path arc;
        arc.Width(kCardRing);
        arc.Height(kCardRing);
        arc.Stretch(Media::Stretch::None);
        arc.StrokeThickness(kCardPen);
        arc.StrokeStartLineCap(Media::PenLineCap::Round);
        arc.StrokeEndLineCap(Media::PenLineCap::Round);
        KikiTb::StatsLog("card build: ring");
        state->cardArcBrush = Media::SolidColorBrush(Colors::White());
        arc.Stroke(state->cardArcBrush);
        stage.Children().Append(arc);

        Controls::TextBlock num;
        num.FontSize(22);
        num.FontWeight(winrt::Windows::UI::Text::FontWeights::Bold());
        num.Foreground(state->cardTextBrush);
        num.HorizontalAlignment(HorizontalAlignment::Center);
        num.VerticalAlignment(VerticalAlignment::Center);
        stage.Children().Append(num);

        layout.Children().Append(stage);

        Controls::TextBlock caption;
        caption.FontSize(11);
        caption.Foreground(state->cardMutedBrush);
        caption.HorizontalAlignment(HorizontalAlignment::Center);
        caption.Margin({ 0, 6, 0, 4 });
        layout.Children().Append(caption);

        auto addGroup = [&](wchar_t const* title) {
            Shapes::Rectangle line;
            line.Height(1);
            line.Fill(state->cardLineBrush);
            line.Margin({ 0, 8, 0, 8 });
            layout.Children().Append(line);
            Controls::TextBlock head;
            head.Text(title);
            head.FontSize(11);
            head.FontWeight(winrt::Windows::UI::Text::FontWeights::SemiBold());
            head.Foreground(state->cardMutedBrush);
            head.Margin({ 0, 0, 0, 4 });
            layout.Children().Append(head);
        };

        KikiTb::StatsLog("card build: lines");
        state->cardCpu = MakeLineValue(state);
        state->cardCpuBrush = Media::SolidColorBrush(Colors::White());
        state->cardCpu.Foreground(state->cardCpuBrush);
        addGroup(L"Процессор");
        layout.Children().Append(MakeLine(MakeLineName(L"CPU", state), state->cardCpu));

        state->cardGpu = MakeLineValue(state);
        state->cardGpuBrush = Media::SolidColorBrush(Colors::White());
        state->cardGpu.Foreground(state->cardGpuBrush);
        state->cardVram = MakeLineValue(state);
        state->cardVramBrush = Media::SolidColorBrush(Colors::White());
        state->cardVram.Foreground(state->cardVramBrush);
        addGroup(L"Графика");
        layout.Children().Append(MakeLine(MakeLineName(L"GPU", state), state->cardGpu));
        layout.Children().Append(MakeLine(MakeLineName(L"Видеопамять", state), state->cardVram));

        state->cardDown = MakeLineValue(state);
        state->cardUp = MakeLineValue(state);
        addGroup(L"Сеть");
        layout.Children().Append(MakeLine(MakeLineName(L"Отдача", state), state->cardDown));
        layout.Children().Append(MakeLine(MakeLineName(L"Приём", state), state->cardUp));

        KikiTb::StatsLog("card build: assemble");
        card.Child(layout);
        state->card = card;
        state->cardArc = arc;
        state->cardNum = num;
        state->cardCaption = caption;
        state->cardBuilt = true;
    }

    // Значения карточки (без анимации): текст строк и финальная дуга.
    void ApplyCardValues(std::shared_ptr<KikiTb::StatsVisualState> const& state, KikiTb::StatsSample const& s) {
        int const value = std::max(0, MetricValue(s, s.metric));
        state->cardNum.Text(winrt::to_hstring(value));
        state->cardCaption.Text(s.metric == 1 ? L"Процессор" : s.metric == 2 ? L"Графика" : L"Память");
        state->cardArcBrush.Color(LoadColor(value, state->light));
        state->cardArc.Data(CardRingGeometry(value));

        state->cardCpu.Text(PercentText(s.cpu));
        state->cardGpu.Text(PercentText(s.gpu));
        state->cardVram.Text(PercentText(s.vram));
        state->cardDown.Text(SpeedText(s.up));
        state->cardUp.Text(SpeedText(s.down));
        state->cardCpuBrush.Color(LoadColor(s.cpu, state->light));
        state->cardGpuBrush.Color(LoadColor(s.gpu, state->light));
        state->cardVramBrush.Color(LoadColor(s.vram, state->light));
    }

    // Движение карточки: Storyboard на composition-потоке, без тиков UI-потока трея.
    Media::Animation::Storyboard CardMotion(
        std::shared_ptr<KikiTb::StatsVisualState> const& state, double toOpacity, double toShift, int32_t ms, bool closing) {
        using namespace winrt::Windows::UI::Xaml;
        Media::Animation::Storyboard story;
        {
            Media::Animation::CubicEase ease;
            ease.EasingMode(closing ? Media::Animation::EasingMode::EaseIn : Media::Animation::EasingMode::EaseOut);
            Media::Animation::DoubleAnimation opacity;
            opacity.Duration(Duration(winrt::Windows::Foundation::TimeSpan{ std::chrono::milliseconds(ms) }));
            opacity.From(state->card.Opacity());
            opacity.To(toOpacity);
            opacity.EasingFunction(ease);
            Media::Animation::Storyboard::SetTarget(opacity, state->card);
            Media::Animation::Storyboard::SetTargetProperty(opacity, L"Opacity");
            story.Children().Append(opacity);

            Media::Animation::DoubleAnimation slide;
            slide.Duration(Duration(winrt::Windows::Foundation::TimeSpan{ std::chrono::milliseconds(ms) }));
            slide.From(state->cardShift.Y());
            slide.To(toShift);
            slide.EasingFunction(ease);
            Media::Animation::Storyboard::SetTarget(slide, state->cardShift);
            Media::Animation::Storyboard::SetTargetProperty(slide, L"Y");
            story.Children().Append(slide);
        }
        std::weak_ptr<KikiTb::StatsVisualState> weak = state;
        story.Completed([weak, closing](auto const& sender, auto const&) {
            auto state = weak.lock();
            if (!state || !closing || !state->cardClosing) return;
            if (auto story = sender.try_as<Media::Animation::Storyboard>()) story.Stop();
            state->cardClosing = false;
            try {
                if (state->cardStory) state->cardStory.Stop();
                state->cardStory = nullptr;
                state->popup.IsOpen(false);
                state->card.Opacity(1.0);
                state->cardShift.Y(0.0);
            } catch (...) { KikiTb::StatsException("card close"); }
        });
        return story;
    }

    void StopCardMotion(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        if (state->cardStory) {
            try { state->cardStory.Stop(); } catch (...) {}
            state->cardStory = nullptr;
        }
    }

    // Показ/скрытие карточки над кольцом. Только с owner UI thread.
    void ShowStatsCard(std::shared_ptr<KikiTb::StatsVisualState> const& state, bool show) {
        using namespace winrt::Windows::UI::Xaml;
        try {
            if (!show) {
                if (!state->popup || !state->popup.IsOpen()) return;
                if (!state->card || !state->cardShift) { state->popup.IsOpen(false); return; }
                // Плавное закрытие: 160 мс, уход вниз на 10 DIP.
                StopCardMotion(state);
                state->cardClosing = true;
                state->cardStory = CardMotion(state, 0.0, 10.0, 160, true);
                state->cardStory.Begin();
                return;
            }
            if (!state->popup || !state->box || state->retired.load()) return;
            if (state->popup.IsOpen()) {
                // Курсор вернулся во время закрытия: снова показать.
                if (state->cardClosing) {
                    StopCardMotion(state);
                    state->cardClosing = false;
                    state->cardStory = CardMotion(state, 1.0, 0.0, 300, false);
                    state->cardStory.Begin();
                }
                return;
            }
            if (!state->cardBuilt) BuildStatsCard(state);
            KikiTb::StatsLog("card show: built=%d", state->card ? 1 : 0);
            if (!state->card) return;
            double const opacity = std::clamp(state->last.opacity, 0, 95) / 100.0;
            bool const blur = state->last.blur != 0;
            KikiTb::StatsLog("card show: material");
            state->popup.Child(state->card);
            // Размытие с настраиваемым радиусом (MMF blur = px*10): кисть с backdrop-семантикой,
            // она держит скругления Border и не заливает окно попапа. Тинт alpha = opacity (0 = без тинта).
            if (blur) {
                try {
                    auto compositor = winrt::Windows::UI::Xaml::Hosting::ElementCompositionPreview::GetElementVisual(state->box).Compositor();
                    if (!state->cardBlurBrush || std::fabs(state->cardBlurOpacity - opacity) > 0.001 || state->cardBlurRadius != state->last.blur) {
                        using namespace winrt::Windows::Foundation::Numerics;
                        float4 tint = state->light
                            ? float4{ 1.0f, 1.0f, 1.0f, static_cast<float>(opacity) }
                            : float4{ 43.0f / 255.0f, 43.0f / 255.0f, 43.0f / 255.0f, static_cast<float>(opacity) };
                        float const radius = std::clamp(state->last.blur, 0, 400) / 10.0f;
                        state->cardBlurBrush = winrt::make<XamlBlurBrush>(compositor, radius, tint);
                        state->cardBlurOpacity = opacity;
                        state->cardBlurRadius = state->last.blur;
                    }
                    state->card.Background(state->cardBlurBrush);
                } catch (...) { KikiTb::StatsException("card blur brush"); }
            } else {
                state->cardBackground.Opacity(opacity);
                state->card.Background(state->cardBackground);
            }
            ApplyCardValues(state, state->last);
            KikiTb::StatsLog("card show: values");
            state->card.Measure({ 208, 2000 });
            auto const size = state->card.DesiredSize();
            auto root = state->box.XamlRoot();
            if (!root) { KikiTb::StatsLog("card: no XamlRoot"); return; }
            auto point = state->box.TransformToVisual(nullptr).TransformPoint({ 0, 0 });
            double const rootW = root.Size().Width;
            double x = point.X + kRingSize / 2.0 - size.Width / 2.0;
            x = std::clamp(x, 8.0, std::max(8.0, rootW - size.Width - 8.0));
            // XamlRoot появляется у кольца только после вставки в дерево: до этого попап острова не видит.
            try {
                if (!state->popup.XamlRoot()) state->popup.XamlRoot(root);
            } catch (...) { KikiTb::StatsException("card show: XamlRoot"); }
            state->popup.HorizontalOffset(x);
            state->popup.VerticalOffset(point.Y - 8.0 - size.Height);
            KikiTb::StatsLog("card show: positioned");
            StopCardMotion(state);
            state->card.Opacity(0.0);
            state->cardShift.Y(10.0);
            state->cardStory = CardMotion(state, 1.0, 0.0, 300, false);
            state->cardStory.Begin();
            state->popup.IsOpen(true);
            KikiTb::StatsLog("card open size=%.0fx%.0f at %.0f,%.0f rootW=%.0f blur=%d constrained=%d",
                size.Width, size.Height, x, point.Y - 8.0 - size.Height, rootW, blur ? 1 : 0,
                state->popup.IsConstrainedToRootBounds() ? 1 : 0);
        } catch (...) { KikiTb::StatsException("card show"); }
    }

    void UpdateStatsVisual(
        std::shared_ptr<KikiTb::StatsVisualState> const& state, KikiTb::StatsSample const& sample) {
        using namespace winrt::Windows::UI;
        using namespace winrt::Windows::UI::Xaml;
        KikiTb::StatsSample s = sample;
        s.cpu = s.cpu < 0 ? -1 : std::clamp(s.cpu, 0, 100);
        s.ram = s.ram < 0 ? -1 : std::clamp(s.ram, 0, 100);
        s.gpu = s.gpu < 0 ? -1 : std::clamp(s.gpu, 0, 100);
        s.vram = s.vram < 0 ? -1 : std::clamp(s.vram, 0, 100);
        s.metric = std::clamp(s.metric, 0, 2);
        s.position = std::clamp(s.position, 0, 3);

        int const value = std::max(0, MetricValue(s, s.metric));
        if (value != MetricValue(state->last, state->last.metric) || s.metric != state->last.metric) {
            state->text.Text(winrt::to_hstring(value));
            if (auto brush = state->arcBrush.try_as<Media::SolidColorBrush>()) brush.Color(LoadColor(value, false));
            state->arc.Stroke(state->arcBrush);
            state->arc.Data(value == 0 ? nullptr : RingGeometry(value));
        }
        if (state->cardBuilt && state->popup && state->popup.IsOpen()) {
            ApplyCardValues(state, s);
        }
        state->last = s;

        // Экранная позиция кольца для hover-трекинга (курсор вне XAML-событий).
        // Трей живёт в отдельном XAML-острове: ищем его HWND внутри панели по
        // точке кольца и берём экранный origin острова, а не всей панели.
        try {
            auto root = state->box.XamlRoot();
            if (!root) return;
            auto transform = state->box.TransformToVisual(nullptr);
            auto pos = transform.TransformPoint({ 0, 0 });
            const double scale = root.RasterizationScale();
            // Origin острова трея меняется только при перезапуске панели: ищем HWND
            // не на каждом тике показателей, а изредка, остальное берём из кеша.
            POINT islandOrigin{};
            bool found = false;
            struct IslandSearch { double x, y; POINT origin; bool found; } search{ pos.X * scale, pos.Y * scale, {}, false };
            auto enumChild = [](HWND hwnd, LPARAM param) -> BOOL {
                auto* s = reinterpret_cast<IslandSearch*>(param);
                wchar_t cls[96]{};
                if (!GetClassNameW(hwnd, cls, 96)) return TRUE;
                if (std::wstring_view(cls).find(L"DesktopWindowContentBridge") == std::wstring_view::npos) return TRUE;
                RECT r{};
                if (!GetWindowRect(hwnd, &r)) return TRUE;
                if (s->x >= r.left && s->x < r.right && s->y >= r.top && s->y < r.bottom) {
                    s->origin = { r.left, r.top };
                    s->found = true;
                    return FALSE;
                }
                return TRUE;
            };
            if (!state->islandKnown || ++state->islandChecks % 40 == 0) {
                if (state->taskbarWindow) EnumChildWindows(state->taskbarWindow, enumChild, reinterpret_cast<LPARAM>(&search));
                state->islandFallback = !search.found;
                if (search.found) {
                    state->islandX = search.origin.x;
                    state->islandY = search.origin.y;
                } else {
                    // Остров не найден: точка в координатах острова минус его размер —
                    // позиция относительно правого края панели.
                    RECT bar{};
                    if (state->taskbarWindow && GetWindowRect(state->taskbarWindow, &bar)) {
                        state->islandX = bar.right;
                        state->islandY = bar.top;
                    } else {
                        state->islandFallback = true;
                    }
                }
                state->islandKnown = !state->islandFallback || state->islandX != 0 || state->islandY != 0;
            }
            found = state->islandKnown;
            islandOrigin = { state->islandX, state->islandY };
            if (found && state->islandFallback) {
                search.x -= static_cast<double>(root.Size().Width) * scale;
                search.y = 0;
            }
            if (found) {
                state->screenX.store(islandOrigin.x + static_cast<int>(search.x));
                state->screenY.store(islandOrigin.y + static_cast<int>(pos.Y * scale));
                state->screenW.store(static_cast<int>(kRingSize * scale));
                state->screenH.store(static_cast<int>(kRingSize * scale));
            }
        } catch (...) {}
    }

    void RemoveStatsEntry(std::shared_ptr<KikiTb::StatsVisualState> const& state) {
        if (!state) return;
        state->retired.store(true);  // блокирует in-flight ApplyStats до cleanup
        try {
            auto dispatcher = state->dispatcher;
            auto cleanup = [state] {
                try { ClearStatsVisual(state); }
                catch (...) { KikiTb::StatsException("RemoveStatsEntry cleanup"); }
            };
            if (!dispatcher) { cleanup(); }
            else if (dispatcher.HasThreadAccess()) { cleanup(); }
            else { dispatcher.RunAsync(CoreDispatcherPriority::Normal, cleanup); }
        } catch (...) { KikiTb::StatsException("RemoveStatsEntry dispatch"); }
        state->retired.store(true);
    }
} // namespace

namespace KikiTb {

    bool LogEnabled() noexcept {
        static bool const byEnv =
            GetEnvironmentVariableW(L"KIKISHELL_DEBUG", nullptr, 0) > 0;
        if (byEnv) return true;
        // Флаг-файл включает лог без перезапуска explorer с переменной среды.
        static unsigned counter = 0;
        static bool byFile = false;
        if ((counter++ & 63) == 0) {
            byFile = GetFileAttributesW(LR"(C:\KikiShell\debug.flag)") != INVALID_FILE_ATTRIBUTES;
        }
        return byFile;
    }

    void StatsLog(char const* format, ...) noexcept {
        if (!LogEnabled()) return;
        char message[1536]{};
        va_list args;
        va_start(args, format);
        _vsnprintf_s(message, sizeof(message), _TRUNCATE, format, args);
        va_end(args);
        SYSTEMTIME time{};
        GetLocalTime(&time);
        char line[1792]{};
        _snprintf_s(line, sizeof(line), _TRUNCATE,
            "%02u:%02u:%02u.%03u pid=%lu tid=%lu %s\r\n",
            time.wHour, time.wMinute, time.wSecond, time.wMilliseconds,
            GetCurrentProcessId(), GetCurrentThreadId(), message);
        HANDLE file = CreateFileW(
            LR"(C:\KikiShell\inject.log)",
            FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE) { OutputDebugStringA(line); return; }
        DWORD written{};
        WriteFile(file, line, static_cast<DWORD>(strlen(line)), &written, nullptr);
        CloseHandle(file);
    }

    void StatsException(char const* stage) noexcept {
        HRESULT const hr = winrt::to_hresult();
        StatsLog("%s failed hr=0x%08lX", stage, static_cast<unsigned long>(hr));
    }


    AppearanceService& AppearanceService::Instance() {
        static AppearanceService service;
        return service;
    }

    void AppearanceService::SetDiagnostics(
        Microsoft::WRL::ComPtr<IXamlDiagnostics> diagnostics) {
        std::lock_guard lock(m_mutex);
        m_diagnostics = std::move(diagnostics);
    }

    void AppearanceService::RegisterTaskbar(InstanceHandle frameHandle, HWND window) {
        std::lock_guard lock(m_mutex);
        auto& entry = m_taskbars[frameHandle];
        entry.window = window;
    }

    void AppearanceService::RegisterBackground(InstanceHandle frameHandle, InstanceHandle rectangle) {
        std::lock_guard lock(m_mutex);
        auto it = m_taskbars.find(frameHandle);
        if (it == m_taskbars.end()) return;
        if (!m_diagnostics) return;

        winrt::Windows::UI::Xaml::Shapes::Rectangle shape = nullptr;
        try {
            shape = FromHandle<winrt::Windows::UI::Xaml::Shapes::Rectangle>(
                m_diagnostics.Get(), rectangle);
        } catch (...) { return; }
        if (!shape) return;

        auto& entry = it->second;
        DetachFillGuard(entry.background);
        if (!entry.background) entry.background = std::make_shared<TaskbarState>();
        auto state = entry.background;
        state->background = shape;
        state->dispatcher = shape.Dispatcher();
        // Preserve an applied appearance across taskbar rebuilds.
        if (state->appliedBrush) { try { shape.Fill(state->appliedBrush); } catch (...) {} }
        AttachFillGuard(state);
    }

    void AppearanceService::RegisterBorder(InstanceHandle frameHandle, InstanceHandle rectangle) {
        std::lock_guard lock(m_mutex);
        auto it = m_taskbars.find(frameHandle);
        if (it == m_taskbars.end()) return;
        if (!m_diagnostics) return;

        winrt::Windows::UI::Xaml::Shapes::Rectangle shape = nullptr;
        try {
            shape = FromHandle<winrt::Windows::UI::Xaml::Shapes::Rectangle>(
                m_diagnostics.Get(), rectangle);
        } catch (...) { return; }
        if (!shape) return;

        auto& entry = it->second;
        DetachFillGuard(entry.border);
        if (!entry.border) entry.border = std::make_shared<TaskbarState>();
        auto state = entry.border;
        state->background = shape;
        state->dispatcher = shape.Dispatcher();
        AttachFillGuard(state);
    }

    void AppearanceService::Unregister(InstanceHandle handle) {
        Entry removed;
        {
            std::lock_guard lock(m_mutex);
            auto it = m_taskbars.find(handle);
            if (it == m_taskbars.end()) return;
            removed = std::move(it->second);
            m_taskbars.erase(it);
        }
        auto stats = removed.stats;
        if (stats) stats->retired.store(true);
        auto cleanup = [removed = std::move(removed)] {
            try {
                if (removed.stats) ClearStatsVisual(removed.stats);
                DetachFillGuard(removed.background);
                DetachFillGuard(removed.border);
            } catch (...) { KikiTb::StatsException("Unregister cleanup"); }
        };
        try {
            auto dispatcher = stats ? stats->dispatcher : nullptr;
            if (!dispatcher) { cleanup(); }
            else if (dispatcher.HasThreadAccess()) { cleanup(); }
            else { dispatcher.RunAsync(CoreDispatcherPriority::Normal, cleanup); }
        } catch (...) { KikiTb::StatsException("Unregister dispatch"); }
    }

    int AppearanceService::ApplyAll(int brush, int color) {
        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            char buf[128]; sprintf_s(buf, "ApplyAll called: brush=%d color=%d\r\n", brush, color);
            DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
            CloseHandle(h);
        }
        std::vector<std::shared_ptr<TaskbarState>> states;
        {
            std::lock_guard lock(m_mutex);
            for (auto& [handle, entry] : m_taskbars)
                if (entry.background) states.push_back(entry.background);
        }
        int touched = 0;
        for (auto& state : states) {
            if (!state->dispatcher) {
                HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h != INVALID_HANDLE_VALUE) {
                    const char* m = "ApplyAll: dispatcher is null!\r\n";
                    DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
                    CloseHandle(h);
                }
                continue;
            }
            auto action = state->dispatcher.RunAsync(CoreDispatcherPriority::Normal, [state, brush, color, &touched] {
                try {
                    if (!state->hasOriginal) {
                        state->originalFill = state->background.Fill();
                        state->hasOriginal = true;
                    }
                    HANDLE hd = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (hd != INVALID_HANDLE_VALUE) {
                        try {
                            char buf[256];
                            auto el = state->background;
                            sprintf_s(buf, "ApplyAll diag: size=%.0fx%.0f opacity=%.2f\r\n",
                                el.ActualWidth(), el.ActualHeight(), el.Opacity());
                            DWORD w = 0; WriteFile(hd, buf, (DWORD)strlen(buf), &w, nullptr);
                            auto parent = winrt::Windows::UI::Xaml::Media::VisualTreeHelper::GetParent(el);
                            char pbuf[128] = "ApplyAll diag: parent=(none)\r\n";
                            if (parent) {
                                auto ptype = winrt::get_class_name(parent);
                                std::string pt(ptype.begin(), ptype.end());
                                sprintf_s(pbuf, "ApplyAll diag: parent=%s\r\n", pt.c_str());
                            }
                            WriteFile(hd, pbuf, (DWORD)strlen(pbuf), &w, nullptr);
                        } catch (...) {
                            const char* m = "ApplyAll diag: diag threw\r\n";
                            DWORD w = 0; WriteFile(hd, m, (DWORD)strlen(m), &w, nullptr);
                        }
                        CloseHandle(hd);
                    }
                    state->appliedBrush = MakeBrush(brush, color);
                    state->background.Fill(state->appliedBrush);
                    touched++;
                    HANDLE h3 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h3 != INVALID_HANDLE_VALUE) {
                        char buf[128]; sprintf_s(buf, "ApplyAll: Fill set OK (brush=%d)\r\n", brush);
                        DWORD w = 0; WriteFile(h3, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h3);
                    }
                } catch (...) {}
            });
            try { action.get(); } catch (...) {
                HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (h != INVALID_HANDLE_VALUE) {
                    char buf[128]; sprintf_s(buf, "ApplyAll/SetBorder: action.get() threw\r\n");
                    DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(h);
                }
            }
        }
        return touched;
    }

    void AppearanceService::SetBorderVisibility(bool visible) {
        std::vector<std::shared_ptr<TaskbarState>> states;
        {
            std::lock_guard lock(m_mutex);
            for (auto& [handle, entry] : m_taskbars)
                if (entry.border) states.push_back(entry.border);
        }
        for (auto& state : states) {
            if (!state->dispatcher) continue;
            auto action = state->dispatcher.RunAsync(CoreDispatcherPriority::Normal, [state, visible] {
                try {
                    if (!state->hasOriginal) {
                        state->originalFill = state->background.Fill();
                        state->hasOriginal = true;
                    }
                    if (visible) {
                        state->background.Fill(state->originalFill);
                        state->appliedBrush = nullptr;
                    } else {
                        SolidColorBrush brush;
                        brush.Opacity(0);
                        // Store the hidden brush so the fill guard keeps the line hidden.
                        state->appliedBrush = brush;
                        state->background.Fill(brush);
                    }
                } catch (...) {}
            });
            try { action.get(); } catch (...) {}
        }
    }

    int AppearanceService::ApplyBlur(float blurAmount, int color) {
        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            char buf[128]; sprintf_s(buf, "ApplyBlur called: amount=%.1f color=%d\r\n", blurAmount, color);
            DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
            CloseHandle(h);
        }
        std::vector<std::shared_ptr<TaskbarState>> states;
        {
            std::lock_guard lock(m_mutex);
            for (auto& [handle, entry] : m_taskbars)
                if (entry.background) states.push_back(entry.background);
        }
        int touched = 0;
        for (auto& state : states) {
            if (!state->dispatcher) continue;
            auto action = state->dispatcher.RunAsync(CoreDispatcherPriority::Normal, [state, blurAmount, color, &touched] {
                try {
                    if (!state->hasOriginal) {
                        state->originalFill = state->background.Fill();
                        state->hasOriginal = true;
                    }
                    winrt::Windows::UI::Color tint;
                    tint.A = static_cast<uint8_t>((color >> 24) & 0xFF);
                    tint.B = static_cast<uint8_t>((color >> 16) & 0xFF);
                    tint.G = static_cast<uint8_t>((color >> 8) & 0xFF);
                    tint.R = static_cast<uint8_t>(color & 0xFF);
                    winrt::Windows::Foundation::Numerics::float4 tintHdr = { tint.R / 255.0f, tint.G / 255.0f, tint.B / 255.0f, tint.A / 255.0f };
                    HANDLE hDbg2 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (hDbg2 != INVALID_HANDLE_VALUE) {
                        const char* m = "ApplyBlur: entering callback\r\n";
                        DWORD w = 0; WriteFile(hDbg2, m, (DWORD)strlen(m), &w, nullptr);
                        CloseHandle(hDbg2);
                    }
                    auto compositor2 = winrt::Windows::UI::Xaml::Hosting::ElementCompositionPreview::GetElementVisual(state->background).Compositor();
                    HANDLE hDbg3 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (hDbg3 != INVALID_HANDLE_VALUE) {
                        const char* m = "ApplyBlur: compositor OK\r\n";
                        DWORD w = 0; WriteFile(hDbg3, m, (DWORD)strlen(m), &w, nullptr);
                        CloseHandle(hDbg3);
                    }
                    auto brush = winrt::make<XamlBlurBrush>(compositor2, blurAmount, tintHdr);
                    state->appliedBrush = brush;
                    state->background.Fill(brush);
                    touched++;
                    HANDLE h2 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h2 != INVALID_HANDLE_VALUE) {
                        const char* m = "ApplyBlur: Fill set OK\r\n";
                        DWORD w = 0; WriteFile(h2, m, (DWORD)strlen(m), &w, nullptr);
                        CloseHandle(h2);
                    }
                } catch (...) {}
            });
            try { action.get(); } catch (...) {}
        }
        return touched;
    }

    // Restore = полная выгрузка всего нарисованного на панели:
    // фон/рамка + dock-анимация + кольцо статистики (резидентный UI).
    void AppearanceService::RestoreAll() {
        DockShutdownAll();
        // Рамка трея живёт, пока жив explorer, а событие её повторного Add не приходит:
        // сняв регистрацию, кольцо уже не вернуть без перезапуска explorer. Убираем только
        // нарисованное кольцо, саму рамку оставляем зарегистрированной.
        {
            std::shared_ptr<StatsVisualState> stats;
            {
                std::lock_guard lock(m_mutex);
                stats = m_trayStats;
            }
            if (stats && stats->dispatcher) {
                try {
                    auto cleanup = [stats] { try { ClearStatsVisual(stats); } catch (...) {} };
                    if (stats->dispatcher.HasThreadAccess()) cleanup();
                    else stats->dispatcher.TryRunAsync(CoreDispatcherPriority::Normal, cleanup).get();
                } catch (...) { KikiTb::StatsException("RestoreAll stats cleanup"); }
            }
        }
        StopStatsThread();
        // Кольцо статов — резидентный UI: не зависит от жизни клиента.
        std::vector<std::shared_ptr<TaskbarState>> states;
        {
            std::lock_guard lock(m_mutex);
            for (auto& [handle, entry] : m_taskbars) {
                if (entry.background) states.push_back(entry.background);
                if (entry.border) states.push_back(entry.border);
            }
        }
        for (auto& state : states) {
            if (!state->dispatcher) continue;
            auto action = state->dispatcher.RunAsync(CoreDispatcherPriority::Normal, [state] {
                try {
                    state->appliedBrush = nullptr;
                    if (state->hasOriginal) {
                        state->background.Fill(state->originalFill);
                        state->hasOriginal = false;
                    }
                } catch (...) {}
            });
            try { action.get(); } catch (...) {}
        }
    }

    void AppearanceService::RegisterStatsAnchor(InstanceHandle handle,
        winrt::Windows::UI::Xaml::FrameworkElement const& element) {
        StatsLog("anchor handle=%llu (no overlay target, tray stats only)",
            static_cast<unsigned long long>(handle));
    }

    void AppearanceService::UnregisterTrayStats() {
        std::shared_ptr<StatsVisualState> state;
        {
            std::lock_guard lock(m_mutex);
            state = std::move(m_trayStats);
            m_trayStats = nullptr;
        }
        if (!state) return;
        state->retired.store(true);
        StatsLog("tray stats frame unregistered");
        RemoveStatsEntry(state);
    }

    void AppearanceService::RegisterStatsContainer(
        winrt::Windows::UI::Xaml::FrameworkElement const& element) {
        if (!element) { StatsLog("RegisterStatsContainer null, skip"); return; }
        std::lock_guard lock(m_mutex);
        if (m_trayStats) { StatsLog("RegisterStatsContainer already registered"); return; }
        auto state = std::make_shared<StatsVisualState>();
        state->frame = element;
        state->dispatcher = element.Dispatcher();
        for (auto& [h, entry] : m_taskbars) {
            if (entry.window) { state->taskbarWindow = entry.window; break; }
        }
        m_trayStats = state;
        StatsLog("tray stats frame registered (lazy grid search)");
    }

    // Поиск ребёнка по имени внутри элемента (owner UI thread).
    winrt::Windows::UI::Xaml::FrameworkElement FindStatsChildByName(
        winrt::Windows::UI::Xaml::DependencyObject const& parent,
        wchar_t const* name) {
        using namespace winrt::Windows::UI::Xaml;
        int const count = Media::VisualTreeHelper::GetChildrenCount(parent);
        for (int32_t i = 0; i < count; ++i) {
            if (auto child = Media::VisualTreeHelper::GetChild(parent, i).try_as<FrameworkElement>()) {
                if (child.Name() == name) return child;
            }
        }
        return nullptr;
    }

    // Трей пересоздаёт SystemTrayFrame сразу после инъекции; событие Add новой рамки
    // может не дойти, и кольцо навсегда остаётся без контейнера. Ищем рамку вниз от
    // уже зарегистрированной панели по требованию (первая команда кольца).
    void AppearanceService::RecoverTrayStats() {
        std::shared_ptr<TaskbarState> anchor;
        {
            std::lock_guard lock(m_mutex);
            if (m_trayStats) return;
            for (auto& [handle, entry] : m_taskbars) {
                if (entry.background && entry.background->background && entry.background->dispatcher) {
                    anchor = entry.background;
                    break;
                }
            }
        }
        if (!anchor) return;
        auto work = [anchor] {
            try {
                std::function<DependencyObject(DependencyObject const&, int)> byClass =
                    [&](DependencyObject const& node, int depth) -> DependencyObject {
                    if (!node || depth > 24) return nullptr;
                    if (winrt::get_class_name(node) == L"SystemTray.SystemTrayFrame") return node;
                    int const count = Media::VisualTreeHelper::GetChildrenCount(node);
                    for (int32_t i = 0; i < count; ++i) {
                        auto found = byClass(Media::VisualTreeHelper::GetChild(node, i), depth + 1);
                        if (found) return found;
                    }
                    return nullptr;
                };
                DependencyObject node = anchor->background;
                for (int i = 0; node && i < 64; ++i) {
                    auto cls = winrt::get_class_name(node);
                    if (cls == L"SystemTray.SystemTrayFrame" || cls == L"Taskbar.TaskbarFrame") break;
                    node = Media::VisualTreeHelper::GetParent(node);
                }
                auto frame = node ? byClass(node, 0).try_as<FrameworkElement>() : nullptr;
                if (frame) {
                    AppearanceService::Instance().RegisterStatsContainer(frame);
                    KikiTb::StatsLog("tray stats frame recovered from taskbar tree");
                } else {
                    KikiTb::StatsLog("tray stats frame not found in taskbar tree");
                }
            } catch (...) { KikiTb::StatsException("RecoverTrayStats"); }
        };
        try {
            if (anchor->dispatcher.HasThreadAccess()) work();
            else anchor->dispatcher.TryRunAsync(CoreDispatcherPriority::Normal, work).get();
        } catch (...) { KikiTb::StatsException("RecoverTrayStats dispatch"); }
    }

    int AppearanceService::ApplyStats(int on, KikiTb::StatsSample const& sample) {
        std::vector<std::shared_ptr<StatsVisualState>> targets;
        {
            std::lock_guard lock(m_mutex);
            if (m_trayStats && !m_trayStats->retired.load()) {
                targets.push_back(m_trayStats);
            }
        }
        int touched{};
        for (auto const& state : targets) {
            auto succeeded = std::make_shared<std::atomic<bool>>(false);
            auto work = [state, succeeded, on, sample] {
                if (state->retired.load()) return;
                try {
                    if (!on) {
                        ClearStatsVisual(state);
                        succeeded->store(true);
                        return;
                    }
                    if (!EnsureStatsVisual(state)) return;
                    UpdateStatsVisual(state, sample);
                    succeeded->store(true);
                } catch (...) { KikiTb::StatsException("ApplyStats UI"); }
            };
            try {
                if (state->dispatcher.HasThreadAccess()) {
                    work();
                } else {
                    bool const ran = state->dispatcher.TryRunAsync(
                        CoreDispatcherPriority::Normal, work).get();
                    if (!ran) KikiTb::StatsLog("ApplyStats dispatcher shutting down");
                }
                if (succeeded->load()) ++touched;
            } catch (...) { KikiTb::StatsException("ApplyStats dispatch"); }
        }
        return touched;
    }

    void AppearanceService::StatsThreadLoop(HANDLE stopEvent) {
        HANDLE mapping = nullptr;
        int32_t const* shared = nullptr;
        SIZE_T avail = 0;
        bool lastHover = false;
        bool haveSample = false;
        uint32_t tick = 0;
        KikiTb::StatsSample lastSample;
        try {
            winrt::init_apartment(winrt::apartment_type::multi_threaded);
            for (;;) {
                if (WaitForSingleObject(stopEvent, 50) != WAIT_TIMEOUT) break;
                // Показатели читаем раз в секунду, курсор проверяем каждый тик.
                if (++tick % 10 != 1) goto hoverTick;
                {
                if (!shared) {
                    mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, KikiTb::StatsName);
                    if (!mapping) continue;
                    auto base = static_cast<int32_t const*>(MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 0));
                    MEMORY_BASIC_INFORMATION info{};
                    avail = base && VirtualQuery(base, &info, sizeof(info))
                        ? reinterpret_cast<SIZE_T>(base) + info.RegionSize - reinterpret_cast<SIZE_T>(base)
                        : 0;
                    if (avail < 4 * sizeof(int32_t)) {
                        KikiTb::StatsLog("stats MMF too small");
                        if (base) UnmapViewOfFile(base);
                        CloseHandle(mapping);
                        mapping = nullptr;
                        continue;
                    }
                    shared = base;
                    KikiTb::StatsLog("stats MMF mapped bytes=%zu", static_cast<size_t>(avail));
                }
                int32_t sample[12]{};
                CopyMemory(sample, shared, avail >= 12 * sizeof(int32_t) ? sizeof(sample) : 4 * sizeof(int32_t));

                KikiTb::StatsSample s;
                uint32_t const magic = static_cast<uint32_t>(sample[0]);
                if (magic == 0x4B544234u) {           // 'KTB4': полный снимок + dock-поля [12..23]
                    s.cpu = sample[1]; s.ram = sample[2]; s.gpu = sample[3];
                    s.vram = sample[4]; s.down = sample[5]; s.up = sample[6];
                    s.metric = sample[7]; s.blur = sample[8]; s.opacity = sample[9]; s.position = sample[10];
                } else if (magic == 0x4B544233u) {    // 'KTB3': полный снимок
                    s.cpu = sample[1]; s.ram = sample[2]; s.gpu = sample[3];
                    s.vram = sample[4]; s.down = sample[5]; s.up = sample[6];
                    s.metric = sample[7]; s.blur = sample[8]; s.opacity = sample[9]; s.position = sample[10];
                } else if (magic == 0x4B544253u) {    // 'KTBS': старый формат, три числа
                    s.cpu = sample[1]; s.ram = sample[2]; s.gpu = sample[3];
                } else {
                    continue;
                }
                // UI-поток трогаем только при смене показателей или настроек.
                if (!haveSample || !s.Same(lastSample)) {
                    lastSample = s;
                    haveSample = true;
                    ApplyStats(1, s);
                }

                }
                // Hover: курсор над кольцом, тик 50 мс.
                hoverTick:
                bool overRing = false;
                {
                    if (WaitForSingleObject(stopEvent, 50) != WAIT_TIMEOUT) return;
                    POINT cursor{};
                    GetCursorPos(&cursor);
                    int sx = -1000000, sy = -1000000, sw = 0, sh = 0;
                    {
                        std::lock_guard lock(m_mutex);
                        if (m_trayStats) {
                            sx = m_trayStats->screenX.load();
                            sy = m_trayStats->screenY.load();
                            sw = m_trayStats->screenW.load();
                            sh = m_trayStats->screenH.load();
                        }
                    }
                    if (sx == -1000000) continue;
                    overRing = cursor.x >= sx - 6 && cursor.x <= sx + sw + 6 &&
                               cursor.y >= sy - 6 && cursor.y <= sy + sh + 6;
                }
                if (overRing != lastHover) {
                    lastHover = overRing;
                    std::shared_ptr<StatsVisualState> state;
                    {
                        std::lock_guard lock(m_mutex);
                        state = m_trayStats;
                    }
                    if (state && state->dispatcher) {
                        auto dispatcher = state->dispatcher;
                        try {
                            dispatcher.RunAsync(CoreDispatcherPriority::Normal,
                                [state, show = overRing] {
                                    try { ShowStatsCard(state, show); }
                                    catch (...) { KikiTb::StatsException("card hover"); }
                                });
                        } catch (...) {}
                    }
                }
            }
            winrt::uninit_apartment();
        } catch (...) { KikiTb::StatsException("StatsThreadLoop"); }
        if (shared) UnmapViewOfFile(const_cast<int32_t*>(shared));
        if (mapping) CloseHandle(mapping);
    }

    bool AppearanceService::StartStatsThread() {
        std::lock_guard control(m_statsControl);
        if (m_statsThread.joinable()) return true;
        m_statsStop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        if (!m_statsStop) {
            KikiTb::StatsLog("stats CreateEvent failed err=%lu", GetLastError());
            return false;
        }
        try {
            HANDLE const stop = m_statsStop;
            m_statsThread = std::thread([this, stop] { StatsThreadLoop(stop); });
            return true;
        } catch (...) {
            CloseHandle(m_statsStop);
            m_statsStop = nullptr;
            KikiTb::StatsException("StartStatsThread");
            return false;
        }
    }

    void AppearanceService::StopStatsThread() {
        std::lock_guard control(m_statsControl);
        if (!m_statsThread.joinable()) return;
        SetEvent(m_statsStop);
        m_statsThread.join();
        CloseHandle(m_statsStop);
        m_statsStop = nullptr;
    }

    void AppearanceService::ShutdownNoJoin() {
        // Detach под loader lock: только signal + detach, никакой блокировки.
        if (m_statsStop) SetEvent(m_statsStop);
        std::lock_guard control(m_statsControl);
        if (m_statsThread.joinable()) m_statsThread.detach();
        if (m_statsStop) { CloseHandle(m_statsStop); m_statsStop = nullptr; }
    }

    void AppearanceService::StartServer() {
        bool alreadyStarted = false;
        {
            std::lock_guard lock(m_mutex);
            if (m_serverStarted) { alreadyStarted = true; }
            else { m_serverStarted = true; }
        }
        if (alreadyStarted) return;

        HANDLE mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr,
            PAGE_READWRITE, 0, sizeof(SharedCommand), SharedName);
        if (!mapping) {
            HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (h != INVALID_HANDLE_VALUE) {
                char buf[128]; sprintf_s(buf, "StartServer: CreateFileMapping failed %lu\r\n", GetLastError());
                DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                CloseHandle(h);
            }
            return;
        }
        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            const char* m = "StartServer: CreateFileMapping ok\r\n";
            DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
            CloseHandle(h);
        }
        auto* shared = static_cast<SharedCommand*>(
            MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(SharedCommand)));
        if (!shared) { CloseHandle(mapping); return; }
        ZeroMemory(shared, sizeof(*shared));

        HANDLE cmd = CreateEventW(nullptr, FALSE, FALSE, CmdEvent);
        HANDLE done = CreateEventW(nullptr, FALSE, FALSE, DoneEvent);
        if (!cmd || !done) {
            UnmapViewOfFile(shared);
            CloseHandle(mapping);
            return;
        }

        std::thread([this, mapping, shared, cmd, done] {
            try { winrt::init_apartment(winrt::apartment_type::multi_threaded); }
            catch (...) { KikiTb::StatsException("StartServer init_apartment"); }
            HANDLE client = nullptr;
            HANDLE handles[2] = { cmd, nullptr };

            for (;;) {
                const DWORD count = client ? 2 : 1;
                const DWORD wait = WaitForMultipleObjects(count, handles, FALSE, INFINITE);
                if (client && wait == WAIT_OBJECT_0 + 1) {
                    // Client died: restore and wait for new client.
                    RestoreAll();
                    HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h != INVALID_HANDLE_VALUE) {
                        const char* m = "StartServer: client died, restored, waiting for new client\r\n";
                        DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
                        CloseHandle(h);
                    }
                    if (client) { CloseHandle(client); client = nullptr; handles[1] = nullptr; }
                    shared->clientPid = 0;
                    continue;
                }
                if (wait == WAIT_FAILED) {
                    // Invalid handle or error: close client and retry.
                    if (client) { CloseHandle(client); client = nullptr; handles[1] = nullptr; }
                    shared->clientPid = 0;
                    continue;
                }
                if (wait != WAIT_OBJECT_0 && !(client && wait == WAIT_OBJECT_0 + 1)) break;

                HANDLE hDbg = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                    nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                if (hDbg != INVALID_HANDLE_VALUE) {
                    char buf[128]; sprintf_s(buf, "StartServer: received cmd=%u brush=%d magic=0x%08X\r\n", shared->command, shared->brush, shared->magic);
                    DWORD w = 0; WriteFile(hDbg, buf, (DWORD)strlen(buf), &w, nullptr);
                    CloseHandle(hDbg);
                }
                if (shared->magic != CommandMagic) {
                    HANDLE h2 = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                        nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                    if (h2 != INVALID_HANDLE_VALUE) {
                        char buf[128]; sprintf_s(buf, "StartServer: magic mismatch: got=0x%08X expected=0x%08X\r\n", shared->magic, CommandMagic);
                        DWORD w = 0; WriteFile(h2, buf, (DWORD)strlen(buf), &w, nullptr);
                        CloseHandle(h2);
                    }
                    shared->result = E_INVALIDARG;
                    SetEvent(done); continue;
                }
                if (shared->clientPid && (!client || GetProcessId(client) != shared->clientPid)) {
                    // Restore before switching client.
                    RestoreAll();
                    if (client) { CloseHandle(client); client = nullptr; handles[1] = nullptr; }
                    // GetProcessId below needs QUERY_LIMITED_INFORMATION; without it
                    // every command looked like a client switch and triggered RestoreAll.
                    client = OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, shared->clientPid);
                    if (!client) {
                        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                        if (h != INVALID_HANDLE_VALUE) {
                            char buf[128]; sprintf_s(buf, "StartServer: OpenProcess failed for pid=%lu err=%lu\r\n", shared->clientPid, GetLastError());
                            DWORD w = 0; WriteFile(h, buf, (DWORD)strlen(buf), &w, nullptr);
                            CloseHandle(h);
                        }
                        shared->clientPid = 0;
                        continue;
                    }
                    handles[1] = client;
                }

                HRESULT result = S_OK;
                switch (shared->command) {
                case CmdApply: {
                    // The taskbar registers asynchronously after injection. Reporting S_OK
                    // before that would make the client believe an empty apply succeeded.
                    const int touched = shared->brush == 1
                        ? ApplyBlur(shared->blurRadiusX10 / 10.0f, shared->color)
                        : ApplyAll(shared->brush, shared->color);
                    if (touched == 0) {
                        result = HRESULT_FROM_WIN32(ERROR_NOT_READY);
                        HANDLE h = CreateFileW(L"C:\\KikiShell\\inject.log", FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                            nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
                        if (h != INVALID_HANDLE_VALUE) {
                            const char* m = "StartServer: apply before taskbar registered -> NOT_READY\r\n";
                            DWORD w = 0; WriteFile(h, m, (DWORD)strlen(m), &w, nullptr);
                            CloseHandle(h);
                        }
                    }
                    break;
                }
                case CmdRestore: RestoreAll(); break;
                case CmdStats: {
                    try {
                        bool const enabled = shared->brush != 0;
                        if (!enabled) {
                            StopStatsThread();
                            ApplyStats(0, KikiTb::StatsSample{});
                        } else if (!StartStatsThread()) {
                            result = E_FAIL;
                        } else {
                            KikiTb::StatsSample stats;
                            uint32_t const packed = static_cast<uint32_t>(shared->color);
                            stats.cpu = static_cast<int>(packed & 0xFF);
                            stats.ram = static_cast<int>((packed >> 8) & 0xFF);
                            stats.gpu = static_cast<int>((packed >> 16) & 0xFF);
                            RecoverTrayStats();
                            int const touched = ApplyStats(1, stats);
                            if (touched == 0) {
                                result = HRESULT_FROM_WIN32(ERROR_NOT_READY);
                            }
                        }
                        KikiTb::StatsLog("CmdStats enabled=%d result=0x%08lX",
                            enabled ? 1 : 0, static_cast<unsigned long>(result));
                    } catch (...) {
                        result = winrt::to_hresult();
                        KikiTb::StatsLog("CmdStats exception hr=0x%08lX",
                            static_cast<unsigned long>(result));
                    }
                    break;
                }
                case CmdBorder: SetBorderVisibility(shared->brush != 0); break;
                default: result = E_INVALIDARG; break;
                }
                shared->result = result;
                SetEvent(done);
            }

            if (client) CloseHandle(client);
            CloseHandle(cmd);
            CloseHandle(done);
            UnmapViewOfFile(shared);
            CloseHandle(mapping);
        }).detach();
    }

} // namespace KikiTb

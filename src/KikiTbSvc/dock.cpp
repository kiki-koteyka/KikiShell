// Dock-анимация иконок панели (перенос taskbar-dock-animation-plus в KikiTbSvc).
// События указателя — напрямую через XAML API на Taskbar.TaskbarFrame,
// рендер-цикл — CompositionTarget::Rendering, настройки — из Stats-MMF (KTB4).
#include "dock.hpp"
#include "service.hpp"
#include <windows.h>
#undef GetCurrentTime
#include <winrt/Windows.UI.Xaml.Controls.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.UI.Xaml.Input.h>
#include <winrt/Windows.UI.Input.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Automation.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.Foundation.h>
#include <functional>
#include <chrono>
#include <cmath>
#include <map>
#include <vector>
#include <unordered_map>
#include <unordered_set>
#include <algorithm>

using namespace winrt::Windows::UI::Xaml;
using namespace winrt::Windows::UI::Xaml::Media;
using namespace winrt::Windows::UI::Xaml::Input;
using namespace winrt::Windows::UI::Xaml::Automation;

namespace KikiTb {
    void StatsLog(char const* format, ...) noexcept;
    DockSettings DockSettings::FromInts(int32_t const* raw) {
        DockSettings s;
        // [12]=enabled, [13]=type, [14]=maxScale%, [15]=radius, [16]=spacing%,
        // [17]=bounceDelay, [18]=focusDuration, [19]=noVertBounce, [20]=noBounce,
        // [21]=lerpSpeed, [22]=labels, [23]=exclude.
        s.enabled = raw[12] != 0;
        s.animationType = raw[13];
        s.maxScale = raw[14] / 100.0;
        s.effectRadius = raw[15] > 0 ? raw[15] : 75.0;
        s.spacingFactor = raw[16] / 100.0;
        if (s.spacingFactor < 0) s.spacingFactor = 0.5;
        s.bounceDelay = raw[17] < 0 ? 100 : raw[17];
        s.focusDuration = raw[18] > 0 ? (double)raw[18] : 150.0;
        s.disableVerticalBounce = raw[19] != 0;
        s.disableBounce = raw[20] != 0;
        s.lerpSpeed = raw[21] < 0 ? 0.0 : (raw[21] > 60 ? 60.0 : (double)raw[21]);
        s.labelsMode = raw[22] != 0;
        s.excludeSystemMode = raw[23];
        return s;
    }
    bool DockSettings::Same(DockSettings const& o) const {
        return enabled == o.enabled && animationType == o.animationType
            && maxScale == o.maxScale && effectRadius == o.effectRadius
            && spacingFactor == o.spacingFactor && bounceDelay == o.bounceDelay
            && focusDuration == o.focusDuration
            && disableVerticalBounce == o.disableVerticalBounce
            && disableBounce == o.disableBounce && lerpSpeed == o.lerpSpeed
            && labelsMode == o.labelsMode && excludeSystemMode == o.excludeSystemMode;
    }

    DockSettings ReadDockSettings() {
        DockSettings s;
        HANDLE mapping = OpenFileMappingW(FILE_MAP_READ, FALSE, L"Local\\KikiTbStats2");
        if (!mapping) return s;
        auto base = static_cast<int32_t const*>(MapViewOfFile(mapping, FILE_MAP_READ, 0, 0, 24 * sizeof(int32_t)));
        if (base) {
            int32_t raw[24]{};
            MEMORY_BASIC_INFORMATION info{};
            if (VirtualQuery(base, &info, sizeof(info))) {
                auto avail = reinterpret_cast<SIZE_T>(base) + info.RegionSize - reinterpret_cast<SIZE_T>(base);
                CopyMemory(raw, base, avail >= 24 * sizeof(int32_t) ? sizeof(raw) : avail);
                if (static_cast<uint32_t>(raw[0]) == 0x4B544234u) s = DockSettings::FromInts(raw); // 'KTB4'
            }
            UnmapViewOfFile(base);
        }
        CloseHandle(mapping);
        return s;
    }
}

namespace {

    using KikiTb::DockSettings;

    enum class Edge { Bottom, Top, Left, Right };

    struct IconState { double scale = 1.0; double translate = 0.0; };

    struct IconInfo {
        winrt::weak_ref<FrameworkElement> element;
        double centerX = 0.0;
        double size = 0.0;
        IconState state;
    };

    struct HostSignature { int count = -1; double width = -1.0; uint64_t hash = 0; };

    struct DockContext {
        winrt::weak_ref<FrameworkElement> frame;
        winrt::weak_ref<FrameworkElement> host;
        std::vector<IconInfo> icons;
        HostSignature lastSig{};
        std::chrono::steady_clock::time_point lastDirtyCheck{};
        Edge edge = Edge::Bottom;
        bool isVertical = false;
        bool initialized = false;
        HWND trayWindow = nullptr;
        RECT lastTrayRect{};
    };

    struct FrameEntry {
        DockContext ctx;
        winrt::event_token movedToken{};
        winrt::event_token exitedToken{};
    };

    std::map<void*, FrameEntry> g_entries;
    std::atomic<void*> g_active{ nullptr };
    winrt::event_token g_renderingToken{};
    std::atomic<bool> g_renderingHooked{ false };

    DockSettings g_settings;
    std::atomic<double> g_lastMouseAxis{ -1.0 };
    std::atomic<bool> g_bouncing{ false };
    std::atomic<double> g_bounceIntensity{ 0.0 };
    std::atomic<double> g_intensity{ 0.0 };
    std::chrono::steady_clock::time_point g_lastRenderTime{};
    std::chrono::steady_clock::time_point g_lastSignificantMove{};
    std::chrono::steady_clock::time_point g_bounceStart{};

    constexpr double MouseStopThreshold = 0.5;
    constexpr double BouncePeriodMs = 1200.0;
    constexpr double BounceScaleAmount = 0.05;
    constexpr double BounceTranslate = -4.0;

    void OnRendering(winrt::Windows::Foundation::IInspectable const&,
                     winrt::Windows::Foundation::IInspectable const&);

    void StartRendering() {
        if (g_renderingHooked.exchange(true)) return;
        g_lastRenderTime = std::chrono::steady_clock::now();
        try {
            g_renderingToken = Media::CompositionTarget::Rendering(OnRendering);
        } catch (...) { g_renderingHooked.store(false); }
    }

    void StopRendering() {
        if (g_renderingHooked.exchange(false)) {
            try { Media::CompositionTarget::Rendering(g_renderingToken); } catch (...) {}
        }
    }

    HWND CurrentThreadTrayWindow() {
        DWORD tid = GetCurrentThreadId();
        HWND primary = FindWindowW(L"Shell_TrayWnd", nullptr);
        if (primary && GetWindowThreadProcessId(primary, nullptr) == tid) return primary;
        HWND sec = nullptr;
        while ((sec = FindWindowExW(nullptr, sec, L"Shell_SecondaryTrayWnd", nullptr))) {
            if (GetWindowThreadProcessId(sec, nullptr) == tid) return sec;
        }
        POINT pt{};
        if (GetCursorPos(&pt)) {
            HMONITOR mon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            if (mon) {
                if (primary && MonitorFromWindow(primary, MONITOR_DEFAULTTONULL) == mon) return primary;
                sec = nullptr;
                while ((sec = FindWindowExW(nullptr, sec, L"Shell_SecondaryTrayWnd", nullptr))) {
                    if (MonitorFromWindow(sec, MONITOR_DEFAULTTONULL) == mon) return sec;
                }
            }
        }
        return primary;
    }

    void UpdateEdge(DockContext& ctx) {
        auto frame = ctx.frame.get();
        if (!frame) return;
        HWND hwnd = ctx.trayWindow;
        if (!hwnd || !IsWindow(hwnd)) {
            hwnd = CurrentThreadTrayWindow();
            ctx.trayWindow = hwnd;
        }
        if (!hwnd) {
            ctx.edge = frame.ActualWidth() < frame.ActualHeight() ? Edge::Left : Edge::Bottom;
            ctx.isVertical = ctx.edge == Edge::Left || ctx.edge == Edge::Right;
            return;
        }
        RECT rect{};
        if (!GetWindowRect(hwnd, &rect)) return;
        if (rect.left == ctx.lastTrayRect.left && rect.top == ctx.lastTrayRect.top &&
            rect.right == ctx.lastTrayRect.right && rect.bottom == ctx.lastTrayRect.bottom) return;
        ctx.lastTrayRect = rect;
        LONG w = rect.right - rect.left, h = rect.bottom - rect.top;
        HMONITOR mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        MONITORINFO mi{ sizeof(mi) };
        bool haveMonitor = mon && GetMonitorInfoW(mon, &mi);
        if (w < h) {
            ctx.edge = haveMonitor && rect.left <= mi.rcMonitor.left + (mi.rcMonitor.right - mi.rcMonitor.left) / 2
                ? Edge::Left : Edge::Right;
        } else {
            ctx.edge = haveMonitor && rect.top <= mi.rcMonitor.top + (mi.rcMonitor.bottom - mi.rcMonitor.top) / 2
                ? Edge::Top : Edge::Bottom;
        }
        ctx.isVertical = ctx.edge == Edge::Left || ctx.edge == Edge::Right;
    }

    double CalculateScale(double distance, double radius, double maxScale) {
        if (distance > radius) return 1.0;
        double t = distance / radius;
        double factor;
        switch (g_settings.animationType) {
            case 1: factor = 1.0 - t; break;
            case 2: factor = std::pow(1.0 - t, 3); break;
            default: factor = (std::cos(t * 3.14159265358979323846) + 1.0) / 2.0; break;
        }
        if (factor < 0) factor = 0;
        return (maxScale - 1.0) * factor + 1.0;
    }

    void ResetTransforms(FrameworkElement const& element) {
        auto tg = element.RenderTransform().try_as<TransformGroup>();
        if (!tg || tg.Children().Size() < 4) return;
        if (auto waveScale = tg.Children().GetAt(0).try_as<ScaleTransform>()) { waveScale.ScaleX(1.0); waveScale.ScaleY(1.0); }
        if (auto waveTranslate = tg.Children().GetAt(1).try_as<TranslateTransform>()) { waveTranslate.X(0.0); waveTranslate.Y(0.0); }
        if (auto bounceScale = tg.Children().GetAt(2).try_as<ScaleTransform>()) { bounceScale.ScaleX(1.0); bounceScale.ScaleY(1.0); }
        if (auto bounceTranslate = tg.Children().GetAt(3).try_as<TranslateTransform>()) { bounceTranslate.X(0.0); bounceTranslate.Y(0.0); }
    }

    void ResetAllScales(std::vector<IconInfo>& icons) {
        for (auto& info : icons) {
            if (auto element = info.element.get()) {
                try { ResetTransforms(element); } catch (...) {}
            }
        }
    }

    // Origin: у нижней панели масштаб растёт от низа, bounce идёт вверх.
    void ApplyIconOrigin(FrameworkElement const& element, DockContext const& ctx, double width) {
        float xOrigin = 0.5f, yOrigin = 0.5f;
        if (ctx.isVertical) {
            xOrigin = ctx.edge == Edge::Left ? 0.0f : 1.0f;
        } else {
            yOrigin = g_settings.disableVerticalBounce ? 0.5f : (ctx.edge == Edge::Top ? 0.0f : 1.0f);
        }
        if (g_settings.labelsMode) {
            float proportion = width > 0 ? 24.0f / static_cast<float>(width) : 0.5f;
            if (ctx.isVertical) element.RenderTransformOrigin({ xOrigin, proportion });
            else element.RenderTransformOrigin({ proportion, yOrigin });
        } else {
            if (ctx.isVertical) element.RenderTransformOrigin({ xOrigin, yOrigin });
            else element.RenderTransformOrigin({ 0.5f, yOrigin });
        }
    }

    void SetupIcon(IconInfo& info, FrameworkElement const& element, DockContext& ctx) {
        auto tg = element.RenderTransform().try_as<TransformGroup>();
        if (!tg || tg.Children().Size() < 4) {
            tg = TransformGroup();
            tg.Children().Append(ScaleTransform());
            tg.Children().Append(TranslateTransform());
            tg.Children().Append(ScaleTransform());
            tg.Children().Append(TranslateTransform());
            element.RenderTransform(tg);
        }
        double size = ctx.isVertical ? element.ActualHeight() : element.ActualWidth();
        info.element = element;
        info.size = size;
        ApplyIconOrigin(element, ctx, size);
    }

    void ApplyAnimation(double mouseAxis, DockContext& ctx, double intensity, double dtSec) {
        std::vector<double> scales(ctx.icons.size());
        std::vector<double> extraWidths(ctx.icons.size());
        double totalExpansion = 0.0;
        size_t closest = static_cast<size_t>(-1);
        double minDistance = g_settings.effectRadius + 1.0;
        for (size_t i = 0; i < ctx.icons.size(); ++i) {
            auto element = ctx.icons[i].element.get();
            if (!element) continue;
            double distance;
            if (g_settings.labelsMode) {
                double start = ctx.icons[i].centerX, end = start + ctx.icons[i].size;
                distance = mouseAxis < start ? start - mouseAxis : mouseAxis > end ? mouseAxis - end : 0.0;
            } else {
                distance = std::abs(mouseAxis - ctx.icons[i].centerX);
            }
            scales[i] = CalculateScale(distance, g_settings.effectRadius, g_settings.maxScale);
            extraWidths[i] = (scales[i] - 1.0) * ctx.icons[i].size * g_settings.spacingFactor;
            totalExpansion += extraWidths[i];
            if (distance < minDistance) { minDistance = distance; closest = i; }
        }

        double bounceScaleFactor = 1.0, bounceOffset = 0.0;
        double bounceIntensity = g_bounceIntensity.load();
        if (bounceIntensity > 0.0 && closest != static_cast<size_t>(-1) &&
            minDistance < g_settings.effectRadius / 2.0) {
            auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
                std::chrono::steady_clock::now() - g_bounceStart).count();
            double t = std::fmod((double)elapsed, BouncePeriodMs) / BouncePeriodMs;
            double wave = std::sin(t * 3.14159265358979323846);
            bounceScaleFactor = 1.0 + wave * BounceScaleAmount * bounceIntensity;
            bounceOffset = wave * BounceTranslate * bounceIntensity;
            if (ctx.isVertical ? ctx.edge == Edge::Left : ctx.edge == Edge::Top) bounceOffset *= -1.0;
        }

        double alpha = 1.0;
        if (g_settings.lerpSpeed > 0.0) alpha = 1.0 - std::exp(-g_settings.lerpSpeed * dtSec);
        alpha = std::clamp(alpha, 0.0, 1.0);

        double cumulativeShift = 0.0;
        for (size_t i = 0; i < ctx.icons.size(); ++i) {
            auto element = ctx.icons[i].element.get();
            if (!element) continue;
            auto tg = element.RenderTransform().try_as<TransformGroup>();
            if (!tg || tg.Children().Size() < 4) continue;
            auto waveScale = tg.Children().GetAt(0).try_as<ScaleTransform>();
            auto waveTranslate = tg.Children().GetAt(1).try_as<TranslateTransform>();
            auto bounceScale = tg.Children().GetAt(2).try_as<ScaleTransform>();
            auto bounceTranslate = tg.Children().GetAt(3).try_as<TranslateTransform>();
            if (!waveScale || !waveTranslate || !bounceScale || !bounceTranslate) continue;

            double finalShift = cumulativeShift + extraWidths[i] / 2.0 - totalExpansion / 2.0;
            cumulativeShift += extraWidths[i];
            double targetScale = 1.0 + (scales[i] - 1.0) * intensity;
            double targetTranslate = finalShift * intensity;
            if (g_settings.lerpSpeed > 0.0) {
                ctx.icons[i].state.scale += (targetScale - ctx.icons[i].state.scale) * alpha;
                ctx.icons[i].state.translate += (targetTranslate - ctx.icons[i].state.translate) * alpha;
            } else {
                ctx.icons[i].state.scale = targetScale;
                ctx.icons[i].state.translate = targetTranslate;
            }
            waveScale.ScaleX(ctx.icons[i].state.scale);
            waveScale.ScaleY(ctx.icons[i].state.scale);
            if (ctx.isVertical) {
                waveTranslate.X(0.0);
                waveTranslate.Y(ctx.icons[i].state.translate);
            } else {
                waveTranslate.X(ctx.icons[i].state.translate);
                waveTranslate.Y(0.0);
            }
            if (i == closest && bounceIntensity > 0.0) {
                bounceScale.ScaleX(bounceScaleFactor);
                bounceScale.ScaleY(bounceScaleFactor);
                if (!g_settings.disableBounce && !g_settings.disableVerticalBounce) {
                    if (ctx.isVertical) { bounceTranslate.X(bounceOffset); bounceTranslate.Y(0.0); }
                    else { bounceTranslate.X(0.0); bounceTranslate.Y(bounceOffset); }
                } else { bounceTranslate.X(0.0); bounceTranslate.Y(0.0); }
            } else {
                bounceScale.ScaleX(1.0);
                bounceScale.ScaleY(1.0);
                bounceTranslate.X(0.0);
                bounceTranslate.Y(0.0);
            }
        }
    }

    uint64_t Fnv1aMix(uint64_t h, uint64_t v) { h ^= v; h *= 1099511628211ULL; return h; }

    HostSignature ComputeHostSignature(FrameworkElement const& host, bool isVertical) {
        HostSignature sig;
        sig.count = Media::VisualTreeHelper::GetChildrenCount(host);
        sig.width = isVertical ? host.ActualHeight() : host.ActualWidth();
        uint64_t h = 1469598103934665603ULL;
        for (int i = 0; i < sig.count; ++i) {
            auto child = Media::VisualTreeHelper::GetChild(host, i).try_as<FrameworkElement>();
            if (!child) continue;
            h = Fnv1aMix(h, reinterpret_cast<uint64_t>(winrt::get_abi(child)));
            double size = isVertical ? child.ActualHeight() : child.ActualWidth();
            h = Fnv1aMix(h, static_cast<uint64_t>(size * 10.0));
        }
        sig.hash = h;
        return sig;
    }

    bool SigDifferent(HostSignature const& a, HostSignature const& b) {
        return a.count != b.count || std::abs(a.width - b.width) > 0.5 || a.hash != b.hash;
    }

    bool IsTaskListButton(FrameworkElement const& e) {
        return e && winrt::get_class_name(e) == L"Taskbar.TaskListButton";
    }

    bool IsTaskListButtonPanel(FrameworkElement const& e) {
        return e && winrt::get_class_name(e) == L"Taskbar.TaskListButtonPanel";
    }

    bool SubtreeHasIconLike(DependencyObject const& root, int depth) {
        if (!root || depth <= 0) return false;
        if (auto fe = root.try_as<FrameworkElement>()) {
            if (IsTaskListButton(fe) || IsTaskListButtonPanel(fe)) return true;
        }
        int const count = Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            if (SubtreeHasIconLike(Media::VisualTreeHelper::GetChild(root, i), depth - 1)) return true;
        }
        return false;
    }

    FrameworkElement FindFirstTaskListButton(FrameworkElement root) {
        if (!root) return nullptr;
        if (IsTaskListButton(root)) return root;
        int const count = Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            auto child = Media::VisualTreeHelper::GetChild(root, i).try_as<FrameworkElement>();
            if (!child) continue;
            if (IsTaskListButton(child)) return child;
            if (auto deep = FindFirstTaskListButton(child)) return deep;
        }
        return nullptr;
    }

    std::wstring Lower(winrt::hstring const& s) {
        std::wstring out(s.c_str(), s.size());
        for (auto& c : out) if (c >= L'A' && c <= L'Z') c += 32;
        return out;
    }

    // Классификация кнопки для ExcludeSystemButtonsMode (start / app / прочее).
    bool MatchesAny(FrameworkElement const& e, std::initializer_list<wchar_t const*> needles) {
        std::wstring cn, name, aid;
        try { cn = Lower(winrt::get_class_name(e)); } catch (...) {}
        try { name = Lower(e.Name()); } catch (...) {}
        try { aid = Lower(AutomationProperties::GetAutomationId(e)); } catch (...) {}
        for (auto needle : needles) {
            std::wstring_view n(needle);
            if (cn.find(n) != std::wstring::npos || name.find(n) != std::wstring::npos ||
                aid.find(n) != std::wstring::npos) return true;
        }
        return false;
    }

    bool ShouldAnimate(FrameworkElement const& e) {
        if (g_settings.excludeSystemMode == 0) return true;
        bool isStart = MatchesAny(e, { L"startbutton" });
        bool isApp = MatchesAny(e, { L"appid:", L".tasklistbutton" });
        if (g_settings.excludeSystemMode == 2) return isApp;
        if (g_settings.excludeSystemMode == 1) return !isStart;
        return true;
    }

    bool FindClassifierNode(FrameworkElement root, FrameworkElement* found) {
        if (!root) return false;
        std::wstring aid, nm;
        try { aid = AutomationProperties::GetAutomationId(root); } catch (...) {}
        try { nm = AutomationProperties::GetName(root); } catch (...) {}
        if (!aid.empty() || !nm.empty()) { *found = root; return true; }
        int const count = Media::VisualTreeHelper::GetChildrenCount(root);
        for (int i = 0; i < count; ++i) {
            auto child = Media::VisualTreeHelper::GetChild(root, i).try_as<FrameworkElement>();
            if (child && FindClassifierNode(child, found)) return true;
        }
        return false;
    }

    FrameworkElement FindSmartHost(FrameworkElement const& frame) {
        std::vector<FrameworkElement> nodes;
        std::vector<FrameworkElement> stack;
        stack.push_back(frame);
        while (!stack.empty()) {
            auto cur = stack.back();
            stack.pop_back();
            if (!cur) continue;
            nodes.push_back(cur);
            int const count = Media::VisualTreeHelper::GetChildrenCount(cur);
            for (int i = 0; i < count; ++i) {
                if (auto child = Media::VisualTreeHelper::GetChild(cur, i).try_as<FrameworkElement>())
                    stack.push_back(child);
            }
        }
        FrameworkElement best = nullptr;
        int bestHits = 0;
        double bestWidth = 0.0;
        for (auto const& node : nodes) {
            int const count = Media::VisualTreeHelper::GetChildrenCount(node);
            if (count < 3 || count > 120) continue;
            int hits = 0;
            for (int i = 0; i < count; ++i) {
                if (SubtreeHasIconLike(Media::VisualTreeHelper::GetChild(node, i), 5)) ++hits;
            }
            if (hits >= 3 && (hits > bestHits || (hits == bestHits && node.ActualWidth() > bestWidth))) {
                best = node;
                bestHits = hits;
                bestWidth = node.ActualWidth();
            }
        }
        return best;
    }

    void RefreshIcons(DockContext& ctx) {
        auto frame = ctx.frame.get();
        if (!frame) return;
        std::unordered_map<void*, IconState> prevStates;
        std::unordered_set<void*> prevElements;
        for (auto& old : ctx.icons) {
            if (auto e = old.element.get()) {
                prevStates[winrt::get_abi(e)] = old.state;
                prevElements.insert(winrt::get_abi(e));
            }
        }
        std::vector<IconInfo> newIcons;

        auto host = ctx.host.get();
        if (!host) {
            host = FindSmartHost(frame);
            if (host) ctx.host = host;
        }

        try {
            if (host) {
                int const count = Media::VisualTreeHelper::GetChildrenCount(host);
                for (int i = 0; i < count; ++i) {
                    auto child = Media::VisualTreeHelper::GetChild(host, i).try_as<FrameworkElement>();
                    if (!child) continue;
                    FrameworkElement classifier = nullptr;
                    FindClassifierNode(child, &classifier);
                    bool animate = g_settings.excludeSystemMode == 0 ||
                        ShouldAnimate(classifier ? classifier : child);
                    FrameworkElement target = FindFirstTaskListButton(child);
                    if (!target) target = child;
                    if (!animate) {
                        if (prevElements.contains(winrt::get_abi(target))) ResetTransforms(target);
                        if (child != target && prevElements.contains(winrt::get_abi(child))) ResetTransforms(child);
                        continue;
                    }
                    IconInfo info;
                    try { SetupIcon(info, target, ctx); } catch (...) { continue; }
                    auto point = target.TransformToVisual(frame).TransformPoint({ 0, 0 });
                    info.centerX = ctx.isVertical ? point.Y + (info.size / 2.0) : point.X + (info.size / 2.0);
                    if (g_settings.labelsMode) info.centerX = ctx.isVertical ? point.Y : point.X;
                    auto it = prevStates.find(winrt::get_abi(target));
                    if (it != prevStates.end()) info.state = it->second;
                    newIcons.push_back(info);
                }
                ctx.lastSig = ComputeHostSignature(host, ctx.isVertical);
            } else {
                std::function<void(FrameworkElement)> recurse = [&](FrameworkElement element) {
                    if (!element) return;
                    if (IsTaskListButton(element) || IsTaskListButtonPanel(element)) {
                        bool animate = true;
                        FrameworkElement classifier = nullptr;
                        FindClassifierNode(element, &classifier);
                        if (g_settings.excludeSystemMode != 0) animate = ShouldAnimate(classifier ? classifier : element);
                        if (animate) {
                            IconInfo info;
                            try { SetupIcon(info, element, ctx); } catch (...) { return; }
                            auto point = element.TransformToVisual(frame).TransformPoint({ 0, 0 });
                            info.centerX = ctx.isVertical ? point.Y + (info.size / 2.0) : point.X + (info.size / 2.0);
                            if (g_settings.labelsMode) info.centerX = ctx.isVertical ? point.Y : point.X;
                            auto it = prevStates.find(winrt::get_abi(element));
                            if (it != prevStates.end()) info.state = it->second;
                            newIcons.push_back(info);
                        }
                    }
                    int const count = Media::VisualTreeHelper::GetChildrenCount(element);
                    for (int i = 0; i < count; ++i) {
                        if (auto child = Media::VisualTreeHelper::GetChild(element, i).try_as<FrameworkElement>())
                            recurse(child);
                    }
                };
                recurse(frame);
            }
        } catch (...) {}

        std::sort(newIcons.begin(), newIcons.end(),
            [](IconInfo const& a, IconInfo const& b) { return a.centerX < b.centerX; });
        ctx.icons = std::move(newIcons);
        ctx.initialized = true;
    }

    bool RebaseIconGeometry(DockContext& ctx) {
        auto frame = ctx.frame.get();
        if (!frame) return false;
        bool changed = false;
        for (auto it = ctx.icons.begin(); it != ctx.icons.end();) {
            if (!it->element.get()) { it = ctx.icons.erase(it); changed = true; }
            else ++it;
        }
        for (auto& info : ctx.icons) {
            auto e = info.element.get();
            if (!e) continue;
            try {
                double oldX = info.centerX, oldSize = info.size;
                auto point = e.TransformToVisual(frame).TransformPoint({ 0, 0 });
                double size = ctx.isVertical ? e.ActualHeight() : e.ActualWidth();
                info.size = size;
                ApplyIconOrigin(e, ctx, size);
                info.centerX = ctx.isVertical ? point.Y + (size / 2.0) : point.X + (size / 2.0);
                if (g_settings.labelsMode) info.centerX = ctx.isVertical ? point.Y : point.X;
                if (std::abs(info.centerX - oldX) > 0.5 || std::abs(size - oldSize) > 0.5) changed = true;
            } catch (...) {}
        }
        if (changed && ctx.icons.size() > 1) {
            std::sort(ctx.icons.begin(), ctx.icons.end(),
                [](IconInfo const& a, IconInfo const& b) { return a.centerX < b.centerX; });
        }
        return changed;
    }

    void OnRendering(winrt::Windows::Foundation::IInspectable const&,
                     winrt::Windows::Foundation::IInspectable const&) {
        try {
            auto now = std::chrono::steady_clock::now();
            double deltaTime = std::chrono::duration_cast<std::chrono::milliseconds>(
                now - g_lastRenderTime).count();
            g_lastRenderTime = now;
            double dtSec = std::max(0.0, deltaTime) / 1000.0;

            // Настройки перечитываем раз в ~1 с (MMF-чтение дешёвое).
            static auto lastSettingsRead = std::chrono::steady_clock::time_point{};
            if (now - lastSettingsRead > std::chrono::milliseconds(1000)) {
                lastSettingsRead = now;
                auto fresh = KikiTb::ReadDockSettings();
                if (!fresh.Same(g_settings)) {
                    g_settings = fresh;
                    for (auto& [key, entry] : g_entries) {
                        ResetAllScales(entry.ctx.icons);
                        entry.ctx.initialized = false;
                        entry.ctx.icons.clear();
                    }
                }
            }

            if (!g_settings.enabled) {
                for (auto& [key, entry] : g_entries) {
                    ResetAllScales(entry.ctx.icons);
                    entry.ctx.icons.clear();
                    entry.ctx.initialized = false;
                }
                g_intensity.store(0.0);
                g_bounceIntensity.store(0.0);
                g_bouncing.store(false);
                g_active.store(nullptr);
                StopRendering();
                return;
            }

            // Интенсивность: FocusIn/FocusOut.
            double intensityChange = deltaTime / g_settings.focusDuration;
            double intensity = g_intensity.load();
            bool inside = false;
            void* activeKey = g_active.load();
            if (activeKey && g_entries.contains(activeKey)) {
                inside = true;
                intensity = std::min(1.0, intensity + intensityChange);
            } else {
                intensity = std::max(0.0, intensity - intensityChange);
            }
            g_intensity.store(intensity);

            if (!inside && intensity <= 0.0) {
                if (activeKey && g_entries.contains(activeKey)) {
                    auto& entry = g_entries.at(activeKey);
                    ResetAllScales(entry.ctx.icons);
                    entry.ctx.icons.clear();
                    entry.ctx.initialized = false;
                }
                g_active.store(nullptr);
                g_lastMouseAxis.store(-1.0);
                g_bouncing.store(false);
                StopRendering();
                return;
            }

            if (!activeKey || !g_entries.contains(activeKey)) return;
            auto& ctx = g_entries.at(activeKey).ctx;

            if (!ctx.initialized) RefreshIcons(ctx);

            // Грязь: структура/геометрия хоста меняется при запуске/закрытии окон.
            if (inside) {
                auto sinceCheck = std::chrono::duration_cast<std::chrono::milliseconds>(
                    now - ctx.lastDirtyCheck).count();
                if (sinceCheck > 120) {
                    ctx.lastDirtyCheck = now;
                    UpdateEdge(ctx);
                    auto host = ctx.host.get();
                    if (!host) {
                        auto frame = ctx.frame.get();
                        if (frame) { host = FindSmartHost(frame); if (host) ctx.host = host; }
                    }
                    if (host) {
                        auto sig = ComputeHostSignature(host, ctx.isVertical);
                        if (SigDifferent(sig, ctx.lastSig)) RefreshIcons(ctx);
                        else RebaseIconGeometry(ctx);
                        ctx.lastSig = sig;
                    }
                }
            }

            if (ctx.icons.empty()) {
                RefreshIcons(ctx);
                if (ctx.icons.empty()) return;
            }

            // Bounce: «дыхание» после остановки курсора.
            double bounceTarget = 0.0;
            if (!g_settings.disableBounce && inside) {
                auto elapsedSinceMove = std::chrono::duration_cast<std::chrono::milliseconds>(
                    now - g_lastSignificantMove).count();
                if (elapsedSinceMove > g_settings.bounceDelay) {
                    if (!g_bouncing.exchange(true)) g_bounceStart = now;
                } else {
                    g_bouncing.store(false);
                }
                if (g_bouncing.load()) bounceTarget = 1.0;
            } else {
                g_bouncing.store(false);
            }
            double bounceFade = g_settings.focusDuration / 1000.0;
            double bounceChange = dtSec / std::max(0.001, bounceFade);
            double bounceIntensity = g_bounceIntensity.load();
            if (bounceTarget > bounceIntensity) bounceIntensity = std::min(bounceTarget, bounceIntensity + bounceChange);
            else bounceIntensity = std::max(bounceTarget, bounceIntensity - bounceChange);
            g_bounceIntensity.store(bounceIntensity);

            double mouseAxis = g_lastMouseAxis.load();
            if (mouseAxis < 0.0) mouseAxis = 0.0;
            ApplyAnimation(mouseAxis, ctx, intensity, dtSec);
        } catch (...) {
            StopRendering();
        }
    }

    void OnPointerMoved(void* key, Input::PointerRoutedEventArgs const& args) {
        try {
            auto it = g_entries.find(key);
            if (it == g_entries.end()) return;
            auto& entry = it->second;
            auto frame = entry.ctx.frame.get();
            if (!frame) return;
            g_active.store(key);
            UpdateEdge(entry.ctx);
            double axis = entry.ctx.isVertical
                ? args.GetCurrentPoint(frame).Position().Y
                : args.GetCurrentPoint(frame).Position().X;
            if (std::abs(axis - g_lastMouseAxis.load()) > MouseStopThreshold) {
                g_lastSignificantMove = std::chrono::steady_clock::now();
            }
            g_lastMouseAxis.store(axis);
            StartRendering();
        } catch (...) {}
    }

    void OnPointerExited(void* key) {
        try {
            if (g_active.load() == key) g_active.store(nullptr);
        } catch (...) {}
    }

} // namespace

namespace KikiTb {

    void DockStart(FrameworkElement const& frame) {
        if (!frame) return;
        void* key = winrt::get_abi(frame);
        if (g_entries.contains(key)) return;
        try {
            FrameEntry entry;
            entry.ctx.frame = frame;
            entry.ctx.trayWindow = CurrentThreadTrayWindow();
            UpdateEdge(entry.ctx);
            // События прямо через XAML API: detours на OnPointerMoved/Exited не нужны.
            entry.movedToken = frame.PointerMoved([key](winrt::Windows::Foundation::IInspectable const&, Input::PointerRoutedEventArgs const& args) {
                try {
                    if (!g_entries.contains(key)) return;
                    OnPointerMoved(key, args);
                } catch (...) {}
            });
            entry.exitedToken = frame.PointerExited([key](winrt::Windows::Foundation::IInspectable const&, Input::PointerRoutedEventArgs const&) {
                try { OnPointerExited(key); } catch (...) {}
            });
            g_entries.emplace(key, std::move(entry));
            StatsLog("dock: frame %p registered, edge=%d", key, (int)entry.ctx.edge);
        } catch (...) {
            StatsLog("dock: register failed");
        }
    }

    void DockStop(FrameworkElement const& frame) {
        if (!frame) return;
        void* key = winrt::get_abi(frame);
        auto it = g_entries.find(key);
        if (it == g_entries.end()) return;
        try {
            if (auto element = it->second.ctx.frame.get()) {
                try { if (it->second.movedToken.value) element.PointerMoved(it->second.movedToken); } catch (...) {}
                try { if (it->second.exitedToken.value) element.PointerExited(it->second.exitedToken); } catch (...) {}
            }
        } catch (...) {}
        if (g_active.load() == key) g_active.store(nullptr);
        ResetAllScales(it->second.ctx.icons);
        g_entries.erase(it);
        if (g_entries.empty()) StopRendering();
    }

    void DockShutdownAll() {
        g_active.store(nullptr);
        for (auto& [key, entry] : g_entries) {
            if (auto element = entry.ctx.frame.get()) {
                try { ResetTransforms(element); } catch (...) {}
            }
        }
        g_entries.clear();
        StopRendering();
        StatsLog("dock: shutdown all");
    }

} // namespace KikiTb

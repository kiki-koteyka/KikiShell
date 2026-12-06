# KikiShell — полный аудит (beam)

## 1. Слайдеры: drag с зажатия любой точки не работает

**P0** `src/KikiShell.App/SliderGrab.cs:22-50` + `GraphiteStyles.xaml:186` + `Windows/VolumeFlyoutWindow.xaml:47-50` + `Windows/MixerWindow.xaml:19-22`

Механизм: `Slider` сам перехватывает `PreviewMouseLeftButtonDown` в класс-обработчике (для `IsMoveToPointEnabled`) **до** instance-обработчика `slider.PreviewMouseLeftButtonDown += OnDown` из `OnEnabledChanged`. Поэтому наш `OnDown` либо не вызывается, либо вызывается после того, как WPF уже сдвинул значение и пометил событие как handled. Дополнительно:
- формула `ratio = point.X / ActualWidth` не учитывает ширину Thumb (`ActualWidth - thumb.ActualWidth`), из-за чего значение сдвигается не под курсор;
- `IsMoveToPointEnabled=True` дублирует перенос значения и конфликтует с ручным `thumb.RaiseEvent`;
- в `VolSlider` шаблонах Thumb — прозрачный прямоугольник, но пустые участки трека не hit-testable, событие приходит от корневого Grid, координаты всё равно относительно `PART_Track` — ок, но RaiseEvent на Thumb не гарантирует старт drag, если класс-обработчик Slider уже пометил событие.

Фикс: регистрировать обработчик через `slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), handledEventsToo: true)`; убрать `IsMoveToPointEnabled=True` из стилей (или оставить только для клавиатуры) и переносить значение вручную с учётом Thumb:
`ratio = Math.Clamp((point.X - thumb.ActualWidth/2) / Math.Max(1, track.ActualWidth - thumb.ActualWidth), 0, 1)`.
Затем `thumb.RaiseEvent(...)` с `MouseLeftButtonDownEvent`. Альтернатива — ручной захват: на `PreviewMouseLeftButtonDown` вычислить значение, `CaptureMouse()` на Thumb, обновлять `Value` в `MouseMove`, освобождать в `MouseUp` (надёжнее, чем RaiseEvent-хак).

## 2. Пиксельный текст на флайаутах

**P0** `Windows/VolumeFlyoutWindow.xaml:1-9`, `MediaFlyoutWindow.xaml`, `MixerWindow.xaml`, `LockKeysFlyoutWindow.xaml`, `NextUpWindow.xaml` + `Services/FlyoutHost.cs:38-45`

Механизм: карточка флайаута имеет полупрозрачный фон `SolidColorBrush(Color.FromArgb(alpha,0,0,0))` где `alpha = FlyoutOpacity*255` (по умолчанию 0.94 → 240/255). WPF отключает ClearType для текста, нарисованного поверх не полностью непрозрачного фона, и переходит на grayscale-сглаживание, что выглядит «пиксельно» на мелких шрифтах. Дополнительно на окнах нет `TextOptions.TextRenderingMode="ClearType" TextOptions.TextFormattingMode="Ideal"` (у FluentFlyout они есть на всех окнах), а анимация `Window.Opacity` в `FlyoutMotion` делает HWND layered на время перехода.

Фикс: (а) сделать фон карточки полностью непрозрачным (`alpha=255`) и управлять прозрачностью через `Window.Opacity`/отдельный overlay; либо гарантировать `FlyoutOpacity=1.0` для текстовых поверхностей; (б) добавить на все 5 флайаут-окон `TextOptions.TextRenderingMode="ClearType" TextOptions.TextFormattingMode="Ideal"`; (в) в `FlyoutMotion` не анимировать `Window.Opacity` ниже 1, а анимировать `Card.Opacity` (уже установлено в 1 через `ApplyCardTint`) — либо завершать анимацию с `FillBehavior.Stop` и форсировать `window.Opacity=1` в `Completed`.

## 3. Настройки флайаутов не применяются

**P1** `MainWindow.xaml.cs:903-985` + `Services/FlyoutHost.cs:47-65` + `Windows/VolumeLine.cs:16-25`

Список «что не доезжает и почему»:
- `VolumeAppearance` пишется в `Application.Current.Resources["FlyoutVolumeAppearance"]` (`MainWindow.xaml.cs:931`), а `VolumeLine` читает через `{DynamicResource ...}`. DP имеет `AffectsRender`, но экземпляры, уже созданные до смены ресурса, не всегда перерисовываются, потому что `RefreshVisibleAppearance()` (`FlyoutHost.cs:61`) итерирует только зарегистрированные в `AppearanceCards` видимые окна и вызывает `ApplyAppearance` → `ApplyCardTint` (тинт/opacity), но **не** трогает `Appearance` у `VolumeLine` и не форсирует `InvalidateVisual`.
- `FlyoutBackdropBlur`: `ApplyAppearance` меняет `SystemBackdropType` только если значение отличается (`FlyoutHost.cs:51`), но для уже видимого окна смена backdrop через `EnableBackdrop` может не примениться без повторного показа; невидимые окна получат backdrop только при следующем `Show*`.
- `FlyoutOpacity`: `ApplyCardTint` обновляет фон только у окон, прошедших `RefreshVisibleAppearance`; если флайаут скрыт в момент смены настройки, фон обновится только при следующем показе (показ вызывает `ApplyAppearance`, так что ок — но без явного flush).
- Тогглы `MediaFlyoutEnabled/VolumeFlyoutEnabled/...` — статические поля `FlyoutHost`, обновляются в `ApplyFlyoutSettings`; работают, но `OnKey` читает их без блокировки — ок.
- `FlushFlyoutSave` сохраняет `_saved`, но `_saved` в `FlyoutsPage` обновляется в обработчиках; если пользователь меняет opacity слайдер, `FlyoutOpacityChanged` обновляет `_saved` и вызывает `SaveFlyoutSettings` → `ApplyFlyoutSettings`. Цепочка корректна, но debounce 350 мс + `ThumbDragging()` (проверяет только `RadiusSlider` основного редактора, не слайдеры флайаутов) может пропустить flush при перетаскивании слайдера флайаута.

Фикс: в `ApplyFlyoutSettings` после смены ресурса вызывать `FlyoutHost.RefreshAllAppearance()` (новый метод, применяющий ко всем окнам, включая невидимые, и вызывающий `InvalidateVisual` у `VolumeLine`); сбросить кэш `AppearanceCards` при смене `VolumeAppearance`; в `FlushFlyoutSave` проверять захват мыши глобально (`Mouse.Captured is Thumb`), а не только `RadiusSlider`.

## 4. Общий `_injected` используется и для панели задач, и для монитора

**P0** `MainWindow.xaml.cs:73` (поле `_injected`) + `MonitorModule.cs:274-292`

Механизм: одно поле `_injected` отвечает и за инжекцию KikiTb для фона панели задач (`ApplyWindows`), и за инжекцию для stats-значка (`PushStatsToTaskbar`). Если пользователь применил фон панели, `_injected=true`, и путь stats считает сервис уже загруженным, пропускает инъектор; при отключённом `MonitorIconEnabled` stats-путь ставит `_injected=false`, что ломает состояние панели задач.

Фикс: ввести отдельное поле `_statsInjectedHost`/`_tbInjected` в `MonitorModule` (или переименовать) и не трогать `_injected` панели задач.

## 5. MediaService: `_startTask` не присваивается в Start()

**P1** `Services/MediaService.cs:45-66`, `95-104`

Механизм: `Start()` вызывает `StartCore()` без сохранения задачи (`_ = StartCore()`), поэтому `_startTask` остаётся null. При первом вызове `RefreshAsync()` (показ медиа-флайаута) выполняется `_startTask ??= StartCore()` — второй запуск `StartCore`, повторная подписка `CurrentSessionChanged`, повторный `_ticker.Start()` на уже запущенном таймере (no-op) и повторная загрузка снапшота. Гонка на `_manager`/`_session`.

Фикс: в `Start()` делать `_startTask = StartCore();` (или `StartCore` возвращать и сохранять), а в `RefreshAsync` ждать существующую задачу.

## 6. Нативный код: захардкоженный лог-путь и буферы

**P2** `src/KikiTbSvc/visualtree.cpp:48-108`, `244-310`

Механизм: `FindAncestor` пишет в `C:\KikiShell\inject.log` при каждом вызове (горячий путь при мутациях visual tree), использует `sprintf_s` в буфер 128/256 байт для строк `type`/`name`, которые могут быть длиннее; `FindAncestor` также логирует на каждый шаг. Это I/O на UI-потоке панели задач и потенциальное переполнение буфера.

Фикс: убрать debug-лог из release-пути (или за `KikiTb::LogEnabled()`), использовать `StringCchPrintf` с проверкой длины, не писать в фиксированный путь.

## 7. Dock: карта `g_entries` без синхронизации и `DockShutdownAll` с UI-объектами

**P1** `src/KikiTbSvc/dock.cpp:118`, `799-811`

Механизм: `std::map<void*, FrameEntry> g_entries` и `g_active` читаются/пишутся из UI-потока панели и из `CompositionTarget::Rendering` (тоже UI-поток) — ок для одного потока. Но `DockShutdownAll()` может быть вызван при выгрузке DLL с произвольного потока и обращается к `FrameworkElement` (RenderTransform, Dispatcher) без маршалинга; `DockStop` снимает токены через `PointerMoved(toke
н) — семантика winrt event revoke? Проверить: `element.PointerMoved(it->second.movedToken)` — в winrt это `revoke`? Да, `event_token` как аргумент revoke; но если токен невалиден, исключение проглочено).

Фикс: маршалировать `DockShutdownAll` через dispatcher фрейма; добавить mutex/проверку потока; в `DockStop` revoke через `-=` или `revoke` явно.

## 8. SliderGrab: вертикальных слайдеров нет, но формула только горизонтальная

**P2** `SliderGrab.cs:36-39`

Механизм: формула предполагает горизонтальный слайдер (`point.X`). Сейчас все слайдеры горизонтальные, но при появлении вертикального хак сломается. Добавить ветку по `slider.Orientation`.

## 9. Утечка/гонка KeyHook dispatcher

**P2** `Services/FlyoutHost.cs:21`, `89-95`

Механизм: `OnKeyPressed` читает `_keyDispatcher` без lock, а `Shutdown()` обнуляет его под lock — data race. Фикс: volatile/atomic или чтение под lock.

## 10. `PushStatsToTaskbar` переинжектит при каждом включении значка

**P2** `MonitorModule.cs:260-302`

Механизм: при выключении значка `_statsInjected=false`, при повторном включении инжектится заново. Лучше держать флаг и отправлять `SendStats(false)` без деинжекции.

## 11. `VolumeService.Publish` не обновляет `_latest` при отсутствии изменений

**P2** `Services/VolumeService.cs:287-293`

Механизм: при неизменных значениях возвращается до записи `_latest`, но `_latest` уже содержит прошлый снапшот — ок. `SnapshotLive` после таймаута возвращает устаревший кэш — приемлемо (документировано).

## 12. `MediaService._loading`/`_reloadPending` без блокировки

**P2** `Services/MediaService.cs:145-214`

Механизм: флаги читаются/пишутся из разных потоков без lock; возможна потеря `reloadPending` или двойной `LoadSnapshotAsync`. Фикс: `Interlocked` или единый dispatcher.

## 13. XAML: `VolumeStylePreview` в редакторе не использует `SliderGrab`

**P2** `MainWindow.xaml:502-515`

Механизм: слайдер предпросмотра стиля громкости переопределяет `Template` вручную и не применяет `SliderGrab`/`IsMoveToPointEnabled`. Клик по нему не тащит. Применить `Style="{StaticResource VolSlider}"` или включить `grab:SliderGrab.Enabled`.

## 14. `MonitorPage` не имеет нижней статусной панели

**P2** `MainWindow.xaml:339-477`

Механизм: страница Монитора использует `SoftActionButton Content="Применить"` внутри контента, а не закреплённую снизу панель. При длинном скролле кнопка уезжает.

## 15. Рекомендация по структуре вкладок

Дизайн-рекомендация (код не менять в этом аудите): единый шаблон страницы:
```
<DockPanel x:Name="XxxPage">
  <Border DockPanel.Dock="Bottom" ... Padding="24,12">
     <DockPanel MaxWidth="1152">
        <SoftActionButton DockPanel.Dock="Right" Content="Применить" .../>
        <TextBlock x:Name="XxxStatus" Style="{StaticResource Hint}"/>
     </DockPanel>
  </Border>
  <SmoothScrollViewer> ... контент ... </SmoothScrollViewer>
</DockPanel>
```
Применить к `WallpaperPage`, `MonitorPage`, `FlyoutsPage`, `ProfilesPage`, `AboutPage` (у About кнопку «Применить» скрыть или заменить на «Перезапустить»). Статусная строка и кнопка всегда видны, как на `TaskbarPage`. Для страниц с двумя Apply (Монитор: настройки + dock) — либо две кнопки в одной нижней панели, либо одна общая «Применить всё».

---

Вердикт: основные блокеры — слайдеры (P0) и пиксельный текст (P0). После фикса этих двух и разделения `_injected` можно считать готовым к сдаче с оговорками (P1/P2).
ГОТОВ К СДАЧЕ: НЕТ

---

## Slider fix v2 (план Б) — ручной захват

**Почему v2 (RaiseEvent-хак) не сработал** (`SliderGrab.cs:34-55`):
- `AddHandler(PreviewMouseLeftButtonDown, handledEventsToo:true)` доходит до нашего хэндлера (да, класс-обработчик `Slider` с `IsMoveToPointEnabled=True` помечает событие handled раньше, но instance-хэндлер с `handledEventsToo` вызывается).
- Attached-свойство через Style Setter применяется ( implicit `Slider` в GraphiteStyles и `VolSlider` в обоих окнах), `OnEnabledChanged` вызывается.
- `thumb.RaiseEvent(MouseLeftButtonDownEvent)` **не** запускает реальный drag/capture в нашей конфигурации: класс-обработчик `Thumb` не трактует синтетическое событие как начало перетаскивания (захват мыши либо не происходит, либо отпускается тут же), а `IsMoveToPointEnabled=True` уже сдвинул значение до нашего хэндлера. Итог — «клик = прыжок, тащи заново».
- `Focusable=False/IsTabStop=False` на Thumb не мешают capture, проблема не в них.

**План Б** — полностью ручной захват, без синтеза событий. Новый `SliderGrab.cs`:

```csharp
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KikiShell.App;

public static class SliderGrab
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(SliderGrab), new PropertyMetadata(false, OnEnabledChanged));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    private sealed class Session
    {
        public required Slider Slider;
        public required Track Track;
        public required Thumb Thumb;
        public bool Completed;
    }

    private static readonly ConditionalWeakTable<Slider, Session> Sessions = new();

    private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider) return;
        if ((bool)e.NewValue)
        {
            slider.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown), true);
            slider.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(OnMove), true);
            slider.PreviewMouseLeftButtonUp += OnUp;
            slider.LostMouseCapture += OnLostCapture;
        }
        else
        {
            slider.RemoveHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnDown));
            slider.RemoveHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(OnMove));
            slider.PreviewMouseLeftButtonUp -= OnUp;
            slider.LostMouseCapture -= OnLostCapture;
        }
    }

    private static void OnDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider || !slider.IsEnabled) return;
        if (slider.Template?.FindName("PART_Track", slider) is not Track track || track.Thumb is not Thumb thumb) return;

        // Ручка сама справляется — не вмешиваемся.
        if (thumb.IsMouseOver
            || ReferenceEquals(e.OriginalSource, thumb)
            || (e.OriginalSource is DependencyObject src && thumb.IsAncestorOf(src)))
            return;

        // Уже идёт захват — выходим.
        if (Mouse.Captured is not null) return;
        if (Sessions.TryGetValue(slider, out _)) return;

        var point = e.GetPosition(track);
        double ratio;
        if (slider.Orientation == System.Windows.Controls.Orientation.Vertical)
        {
            double span = Math.Max(1, track.ActualHeight - thumb.ActualHeight);
            ratio = Math.Clamp((track.ActualHeight - point.Y - thumb.ActualHeight / 2.0) / span, 0, 1);
        }
        else
        {
            double span = Math.Max(1, track.ActualWidth - thumb.ActualWidth);
            ratio = Math.Clamp((point.X - thumb.ActualWidth / 2.0) / span, 0, 1);
        }
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);

        var session = new Session { Slider = slider, Track = track, Thumb = thumb };
        Sessions.Add(slider, session);

        if (!thumb.CaptureMouse())
        {
            Sessions.Remove(slider);
            return;
        }

        // Сохраняем волну/флаги потребителей (VolumeLine, MixerWindow).
        RaiseDragStarted(thumb);
        e.Handled = true;
    }

    private static void OnMove(object sender, MouseEventArgs e)
    {
        if (sender is not Slider slider) return;
        if (!Sessions.TryGetValue(slider, out var session) || session.Completed) return;

        var point = e.GetPosition(session.Track);
        double ratio;
        if (slider.Orientation == System.Windows.Controls.Orientation.Vertical)
        {
            double span = Math.Max(1, session.Track.ActualHeight - session.Thumb.ActualHeight);
            ratio = Math.Clamp((session.Track.ActualHeight - point.Y - session.Thumb.ActualHeight / 2.0) / span, 0, 1);
        }
        else
        {
            double span = Math.Max(1, session.Track.ActualWidth - session.Thumb.ActualWidth);
            ratio = Math.Clamp((point.X - session.Thumb.ActualWidth / 2.0) / span, 0, 1);
        }
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
        e.Handled = true;
    }

    private static void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Slider slider) return;
        if (!Sessions.TryGetValue(slider, out var session) || session.Completed) return;
        session.Completed = true;
        try { session.Thumb.ReleaseMouseCapture(); } catch { }
        Sessions.Remove(slider);
        RaiseDragCompleted(session.Thumb);
        e.Handled = true;
    }

    private static void OnLostCapture(object sender, MouseEventArgs e)
    {
        if (sender is not Slider slider) return;
        if (!Sessions.TryGetValue(slider, out var session) || session.Completed) return;
        session.Completed = true;
        Sessions.Remove(slider);
        RaiseDragCompleted(session.Thumb);
    }

    private static void RaiseDragStarted(Thumb thumb)
    {
        thumb.RaiseEvent(new DragStartedEventArgs(0, 0)
        {
            RoutedEvent = Thumb.DragStartedEvent,
            Source = thumb,
        });
    }

    private static void RaiseDragCompleted(Thumb thumb)
    {
        thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false)
        {
            RoutedEvent = Thumb.DragCompletedEvent,
            Source = thumb,
        });
    }
}
```

**Обязательные правки XAML/кода (иначе дубль переноса значения):**
- `GraphiteStyles.xaml` implicit `Slider`: `IsMoveToPointEnabled="False"` (оставить `local:SliderGrab.Enabled=True`).
- `VolumeFlyoutWindow.xaml` `VolSlider`: `IsMoveToPointEnabled="False"`.
- `MixerWindow.xaml` `VolSlider`: `IsMoveToPointEnabled="False"`.
- `MainWindow.xaml` `VolumeStylePreview`: `IsMoveToPointEnabled="False"`.
- `MixerWindow.xaml.cs` создание `Slider`: убрать `IsMoveToPointEnabled = true` (или `false`).

**Проверка потребителей при программном `Value` change:**
- `MixerWindow.SessionVolumeChanged` подписан на `ValueChanged`, обновляет `Percent.Text` и вызывает `VolumeService.SetSession`. Во время drag `_dragging=true` (через поднятый `DragStarted`), поэтому `OnUpdated` не перезаписывает слайдер.
- `VolumeFlyoutWindow.MasterChanged` обновляет процент/глиф и `SetMaster` на каждый `ValueChanged` — поведение совпадает с нативным drag.
- `VolumeLine` подписан на `ValueChanged` → `InvalidateVisual()`; `DragStarted/Completed` (поднимаются вручную) управляют волной, поэтому во время drag пульс не спамит.
- `FlyoutOpacityValue` обновляется в `FlyoutOpacityChanged`, не зависит от слайдеров громкости.

---

## Флайаут-настройки: остаточные дыры

После добавленного `RefreshAllAppearance` остаются:
1. **Backdrop blur на видимом окне** (`FlyoutHost.ApplyAppearance:50-55`): `EnableBackdrop` вызывается только если `SystemBackdropType` отличается. Если применение не «доехало» (окно уже показано), повторная смена не триггерит `EnableBackdrop`. Фикс: вызывать `EnableBackdrop` безусловно после установки `SystemBackdropType`; при неуспехе — краткий hide/show окна.
2. **VolumeAppearance на уже созданных строках микшера**: DynamicResource + `AffectsRender` должны обновить, но `RefreshAllAppearance` инвалидирует только зарегистрированные окна. Микшер регистрируется только при `ShowAbove`; если он открыт в момент смены — ок (инвалидация пройдёт), если нет — получит текущий ресурс при следующем показе. Ок, но `InvalidateVolumeLines` не дойдёт до скрытого микшера. Фикс: при смене `FlyoutVolumeAppearance` дополнительно пройтись по всем живым `MixerWindow` (или сбросить кэш `AppearanceCards`).
3. **FlyoutOpacity для скрытых окон**: применяется при следующем `Show*` через `ApplyAppearance` — ок, но без явного flush. Уже покрыто `RefreshAllAppearance` для зарегистрированных.
4. **Тогглы enabled-флайаутов**: статические поля обновляются, визуальных окон нет — ок.
5. **`FlushFlyoutSave`**: глобальная проверка `Mouse.Captured is Thumb` уже есть; при ручном захвате (план Б) capture остаётся на Thumb → отложенная запись работает.
6. **`RefreshAllAppearance` глушит исключения** (`catch { }`) — скрывает сбои применения; заменить на `Log.Write`.

---

Вердикт: слайдерный блокер закрывается планом Б (ручной захват + подъём DragStarted/Completed). Флайаут-дыры — P1, не блокируют сдачу, но backdrop blur требует проверки на живом окне.
ГОТОВ К СДАЧЕ: НЕТ

---

## Flyout opacity: root cause

**Цепочка рабочая**: `FlyoutOpacityChanged` (`MainWindow.xaml.cs:988`) → `_saved` → `SaveFlyoutSettings` → `ApplyFlyoutSettings` (`MainWindow.xaml.cs:920`) → `FlyoutHost.FlyoutOpacity = _saved.FlyoutOpacity` + `ApplyCardTint(FlyoutBackgroundPreview)` + `RefreshVisibleAppearance`/`RefreshAllAppearance`. Профиль сохраняет `FlyoutOpacity=0.803`. `ApplyCardTint` (`Services/FlyoutHost.cs:38-45`) выполняется.

**Корень — перцептивный, не кодовый**: `ApplyCardTint` рисует чёрную кисть с `alpha = Clamp(FlyoutOpacity,0.30,1.0)*255` поверх тёмного акрилового бэкдропа окна (`SystemBackdropType=Acrylic`, `FlyoutBackdropBlur=true`). Итоговая яркость карточки `L = L_backdrop * (1 - alpha/255)`. При тёмном бэкдропе (L_backdrop ≈ 0.05–0.30) разница между двумя соседними значениями слайдера:
- 0.80 → 0.94: 2–11 уровней из 255 (L_backdrop 0.05→0.30).
- 0.30 → 1.00: 35 уровней из 255 при L_backdrop=0.20.

Это ниже порога восприятия на акриловой текстуре, поэтому «прозрачность не меняется». Все окна зарегистрированы в `AppearanceCards` через `ApplyAppearance` при показе (Media/Locks/NextUp/Volume/Mixer), `RefreshAllAppearance` доходит до них; исключения глушатся, но `ApplyCardTint` простой и не падает. `VolumeLine` и другие поверхности карточку не перекрывают.

**Фикс (код не применён)**:
1. Не использовать `Window.Opacity` (сломает ClearType) — текст остаётся непрозрачным, как сейчас.
2. Увеличить перцептивный диапазон: вместо одной чёрной alpha-кисти ввести двухслойный фон — при `FlyoutOpacity >= ~0.9` отключать акрил (`BackdropType=None`) и ставить непрозрачный чёрный фон карточки; при более низких значениях включать акрил и рисовать полупрозрачный тинт. Либо заменить тинт на нейтрально-серый базовый цвет с нелинейной кривой (квадрат) alpha, чтобы средние значения сильнее сдвигали яркость.
3. Альтернатива: добавить за карточкой контролируемую подложку (solid mid-gray) вместо системного акрила, чтобы alpha имел опорный светлый/тёмный фон — тогда 0.30 vs 1.00 даст ~100+ уровней.
4. Оставить `ApplyCardTint(card.Opacity=1)` — текст остаётся чётким (ClearType сохраняется).

После фикса ClearType не пострадает: текст рисуется поверх непрозрачного слоя карточки, а не поверх полупрозрачного HWND.
ГОТОВ К СДАЧЕ: НЕТ

---

## Real blur radius v1 (спека)

**Выбранный путь**: Windows.UI.Composition + HostBackdropBrush + Win2D GaussianBlurEffect, управляемый через DWM `DWMWA_USE_HOSTBACKDROPBRUSH=true`. Радиус 0..40 px. MicaWPF `SystemBackdropType` при `radius>0` переводится в `None` (чтобы не было двух систем backdrop), при `radius==0` — возвращается к текущей логике `FlyoutBackdropBlur` (Acrylic/None). Fallback: DWM AccentPolicy (EnableBlurBehind) — радиус не экспонирует, используется только для `radius==0`/деградация на старых сборках.

**NuGet**: `Microsoft.Graphics.Win2D` 1.3.2 (MIT, совместим с net10.0-windows10.0.22000.0). Добавить в csproj:
```xml
<PackageReference Include="Microsoft.Graphics.Win2D" Version="1.3.2" />
```

**Interop-ядро** `Services/FlyoutBlurHost.cs` (новый файл):
```csharp
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Windows.UI.Composition;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;

namespace KikiShell.App.Services;

internal static class FlyoutBlurHost
{
    [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICompositorDesktopInterop
    {
        [PreserveSig] int CreateDesktopWindowTarget(IntPtr hwndTarget, [MarshalAs(UnmanagedType.Bool)] bool isTopmost,
            [MarshalAs(UnmanagedType.IUnknown)] out object target);
    }

    private static readonly Guid Iid = new("29E691FA-4567-4DCA-B319-D0F207EB6807");

    private sealed class State
    {
        public Compositor Compositor = null!;
        public DesktopWindowTarget Target = null!;
        public ContainerVisual Root = null!;
        public SpriteVisual Visual = null!;
        public CompositionEffectBrush Brush = null!;
        public float Radius;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IntPtr, State> States = new();

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int pv, int cb);
    private const int DWMWA_USE_HOSTBACKDROPBRUSH = 17;

    public static void Apply(IntPtr hwnd, float radius, Windows.UI.Color tint)
    {
        if (radius <= 0) { Remove(hwnd); return; }
        if (!States.TryGetValue(hwnd, out var st))
        {
            int v = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref v, sizeof(int));

            var compositor = new Compositor();
            IntPtr punk = Marshal.GetIUnknownForObject(compositor);
            Marshal.QueryInterface(punk, ref Iid, out IntPtr ppv);
            var interop = (ICompositorDesktopInterop)Marshal.GetTypedObjectForIUnknown(ppv, typeof(ICompositorDesktopInterop));
            interop.CreateDesktopWindowTarget(hwnd, isTopmost: false, out object targetObj);
            var target = (DesktopWindowTarget)targetObj;

            var root = compositor.CreateContainerVisual();
            target.Root = root;
            var visual = compositor.CreateSpriteVisual();
            root.Children.InsertAtTop(visual);

            st = new State { Compositor = compositor, Target = target, Root = root, Visual = visual, Radius = radius };
            States.Add(hwnd, st);
        }

        // Win2D effect graph
        var blur = new GaussianBlurEffect
        {
            Source = new CompositionEffectSourceParameter("backdrop"),
            BlurAmount = radius,
            BorderMode = EffectBorderMode.Hard,
        };
        var tintEffect = new ColorSourceEffect { Color = tint };
        var composite = new CompositeEffect
        {
            Sources = { blur, tintEffect },
            Mode = CanvasComposite.SourceOver,
        };

        var factory = CanvasComposition.CreateCompositionEffectFactory(st.Compositor, composite);
        var brush = factory.CreateBrush();
        var hostBackdrop = st.Compositor.CreateHostBackdropBrush();
        brush.SetSourceParameter("backdrop", hostBackdrop);

        st.Visual.Brush = brush;
        st.Brush = brush;
        st.Radius = radius;

        // size sync is done by caller (see Resize)
    }

    public static void Resize(IntPtr hwnd, float w, float h)
    {
        if (States.TryGetValue(hwnd, out var st)) st.Visual.Size = new Vector2(w, h);
    }

    public static void Remove(IntPtr hwnd)
    {
        if (States.TryGetValue(hwnd, out var st))
        {
            st.Target.Root = null;
            st.Brush?.Dispose();
            st.Target?.Dispose();
            st.Compositor?.Dispose();
            // ConditionalWeakTable: remove not supported; mark disposed via flag in real impl
        }
    }
}
```

**Интеграция** в `FlyoutHost.ApplyAppearance` (`Services/FlyoutHost.cs:47-57`):
```csharp
public static int FlyoutBlurRadius { get; set; } = 0; // 0..40

public static void ApplyAppearance(MicaWPF.Controls.MicaWindow window, System.Windows.Controls.Border card)
{
    if (!AppearanceCards.TryGetValue(window, out _)) AppearanceCards.Add(window, card);

    var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
    if (FlyoutBlurRadius > 0)
    {
        window.SystemBackdropType = MicaWPF.Core.Enums.BackdropType.None;
        var tintColor = System.Windows.Media.Color.FromArgb((byte)Math.Round(FlyoutOpacity * 255), 0, 0, 0);
        FlyoutBlurHost.Apply(hwnd, FlyoutBlurRadius, tintColor);
        FlyoutBlurHost.Resize(hwnd, (float)window.ActualWidth, (float)window.ActualHeight);
    }
    else
    {
        FlyoutBlurHost.Remove(hwnd);
        var backdrop = FlyoutBackdropBlur ? MicaWPF.Core.Enums.BackdropType.Acrylic : MicaWPF.Core.Enums.BackdropType.None;
        if (window.SystemBackdropType != backdrop)
        {
            window.SystemBackdropType = backdrop;
            MicaWPF.Core.Extensions.WindowExtension.EnableBackdrop(window, backdrop);
        }
    }
    ApplyCardTint(card);
}
```

**Resize hook**: в каждом флайаут-окне подписаться на `SizeChanged` → `FlyoutBlurHost.Resize(hwnd, ActualWidth, ActualHeight)` (или вызывать из `ApplyAppearance` + обновлять при показе).

**Настройка UI**: добавить слайдер «Радиус размытия» 0..40 в `MainWindow.xaml` (Flyouts page) рядом с тогглом blur; обработчик `FlyoutBlurRadiusChanged` → `_saved.FlyoutBlurRadius` → `SaveFlyoutSettings`. Добавить поле `int FlyoutBlurRadius = 0` в `Profile.cs` с валидацией `>=0 and <=40`.

**Риски**:
1. **ClearType**: окно остаётся непрозрачным (нет `AllowsTransparency`), WPF рисует текст обычным путём поверх DWM-композиции. Host backdrop brush требует `DWMWA_USE_HOSTBACKDROPBRUSH`; проверить на Win10 22000+ (сборка 22000 поддерживает host backdrop brush — да, API добавлен в 22H2? На 22000.0 (21H2) может отсутствовать; в таком случае `DwmSetWindowAttribute` вернёт ошибку — откат к Acrylic).
2. **Конфликт двух backdrop**: при `radius>0` обязательно `SystemBackdropType=None`, иначе DWM и composition будут бороться. При `radius==0` composition выключается, возвращается системный backdrop.
3. **Производительность**: пересоздание effect factory при каждом изменении радиуса (редко). При показе окна — один раз. При перемещении флайаута backdrop автоматически обновляется DWM (host backdrop brush живой).
4. **Z-order/слои**: `isTopmost=false` в `CreateDesktopWindowTarget`, чтобы composition-визуал лёг под WPF-контент. Если WPF-контент всё равно перекрывается — использовать child HWND с `WS_EX_TRANSPARENT` (fallback).
5. **Тинт**: наша alpha-чёрная карта (`ApplyCardTint`) остаётся поверх blur-визуала; при `radius>0` можно снизить alpha тинта, чтобы blur был виден.
6. **Win2D лицензия**: MIT, ок для проекта.

**Тест-план для юзера**:
1. Слайдер «Радиус размытия» 0 → флайаут как сейчас (акрил/none по тогглу).
2. 10/20/40 px → визуально размытие за окном меняется (сравнить с KikiTB r9: при 9 px должно быть похоже).
3. Текст в флайауте ост
ается чётким (ClearType) при любом радиусе.
4. Перемещение окна — blur следует без артефактов.
5. Переключение Dark/Light темы Windows — тинт не ломает читаемость.
6. Радиус 0 — мгновенный возврат к системному backdrop без мерцания.
ГОТОВ К СДАЧЕ: НЕТ

---

## VFW после восстановления: дефекты

1. **BackdropBlur не работает** (`BackdropBlur.cs:43`, лог «The caller must initialize DispatcherQueue…»): `new Compositor()` вызывается на WPF UI-потоке без WinRT `DispatcherQueue`. Фикс: `var dq = Windows.System.DispatcherQueueController.CreateOnCurrentThread();` перед `new Compositor()`. Дополнительно: анимируемое свойство названо неверно — `InsertScalar("GaussianBlurEffect.BlurAmount", …)` при фабрике `new[]{"GaussianBlurEffect.BlurAmount"}`; должно быть `"BlurAmount"` (иначе радиус не меняется после первого). `Compositor.CreateEffectFactory` с `IGraphicsEffect` может отдать нерабочий brush — использовать `CanvasComposition.CreateCompositionEffectFactory`.

2. **BackdropBlur при неудаче оставляет окно «голым»** (`VFW.xaml.cs:114-130`): при `radius>0` фон ставится `Transparent` и backdrop `None`, а при исключении `_blur.SetRadius` делает `Dispose()` — окно остаётся прозрачным без размытия. Фикс: в `catch` вернуть `Background = Surface` и `SystemBackdropType = Acrylic/None` по `FlyoutBackdropBlur`.

3. **Нативный OSD не скрывается по-настоящему** (`VFW.xaml.cs:255-271`, `FindOsdIsland:294-312`): island сдвигается `SetWindowPos(...,-99999,-99999,..., SWP_NOSIZE|NOZORDER|NOACTIVATE)`. На Win11 композиция может не следовать за hwnd-rect, либо OS пересоздаёт остров на каждое нажатие. Фикс: использовать `ShowWindow(island, SW_HIDE)` или `DWMWA_CLOAK=1`, применять ко всем подходящим островам (не кэшировать один handle), повторять hide на каждом `ShowFlyout`. Восстанавливать в `HideFlyout`, а не только `Closed`.

4. **OSD-кэш живёт между показами** (`VFW.xaml.cs:250-254,289`): `_osdHidden=true` после первого показа; следующие `ShowFlyout` пропускают `HideNativeOsd`. Если OS показал новый остров, он остаётся. Фикс: сбрасывать `_osdHidden` в `HideFlyout`/`RestoreNativeOsd` и искать заново каждый раз.

5. **Флайаут не авто-скрывается после drag** (`VFW.xaml.cs:75-80`, `WatchMasterDrag:163-175`): во время drag таймер останавливается (tick видит `IsMouseCaptureWithin`), но после `DragCompleted` никто не вызывает `RestartAutoHide()` → таймер навсегда остановлен. Фикс: в `DragCompleted` вызывать `RestartAutoHide()` (и в MixerWindow аналогично).

6. **UpdateContent перезаписывает слайдер во время drag** (`VFW.xaml.cs:139-150`): `ShowFlyout`/`OnUpdated` вызывают `UpdateContent`, который безусловно ставит `MasterSlider.Value = snap.Master`. При показе во время перетаскивания слайдер прыгает. Фикс: если `_dragging` или `IsAdjusting(MasterSlider)` — обновлять только процент/глиф, не `Value`.

7. **Микшер не пересоздаётся после закрытия** (`VFW.xaml.cs:192-217`, `CreateMixer:219-233`): `_mixer ??= CreateMixer()` не проверяет `IsLoaded`; закрытое окно нельзя показать повторно → исключение в `ExpandClicked`. Фикс: `if (_mixer is null || !_mixer.IsLoaded) _mixer = CreateMixer();` или подписка на `Closed` с обнулением.

8. **HideFlyout не восстанавливает OSD** (`VFW.xaml.cs:68-73`): `RestoreNativeOsd` вызывается только в `Closed`. Auto-hide скрывает окно без восстановления → OSD остаётся скрытым до выхода из приложения (или наоборот не скрывается). Фикс: вызывать `RestoreNativeOsd()` в `HideFlyout` перед/после `_motion.Hide()`.

9. **Прозрачный фон ломает mouse-hit-testing** (`VFW.xaml.cs:122`): `Background = Brushes.Transparent` в blur-пути; MouseEnter/MouseLeave могут не срабатывать над пустыми областями карточки, поэтому auto-hide не перезапускается. Фикс: держать `Background` непрозрачным (Surface) поверх blur-слоя, либо обрабатывать `MouseMove` на окне.

10. **KeepOpen перезапускает анимацию показа** (`VFW.xaml.cs:82-86`): каждый `MouseEnter` вызывает `_motion.Show()`, который при видимом окне возвращает рано — ок, но при `_hiding=true` прерывает скрытие и показывает снова. Может приводить к «застреванию» видимым. Фикс: в `KeepOpen` только `_autoHide.Stop()`, без `_motion.Show()`.

11. **`_muted` не обновляется при клике Mute** (`VFW.xaml.cs:179-182`): `MuteClicked` вызывает `ToggleMute`, но глиф обновится только после публикации `VolumeService.Updated`. Если флайаут скрыт, состояние устареет. Фикс: оптимистично `SetSpeakerGlyph(!_muted)` + `_muted = !_muted` (или дождаться Updated).

12. **`RotateChevron` анимирует из текущего значения** (`VFW.xaml.cs:235-243`): `new DoubleAnimation(angle, …)` без From — при повторных кликах может «дёргаться». Фикс: явно `From = ChevronRotation.Angle` (или `BeginAnimation(..., null)` + присвоение Angle).

13. **`PointerInside` зависит от активного окна** (`VFW.xaml.cs:88-96`): `Mouse.GetPosition(window)` возвращает корректные координаты только если окно видимо; при `ShowActivated=False` и Topmost — ок. Но при свёрнутом/скрытом окне возвращает (0,0), что может считаться «внутри». Добавить `if (!window.IsVisible) return false;` (уже есть) и проверку `IsLoaded`.

14. **`FindOsdIsland` использует System.Windows.Forms.Screen** (`VFW.xaml.cs:307`): зависимость от WinForms; при DPI-масштабировании `screen.Width` в физических пикселях, а `rect` тоже физические — ок, но лучше `SystemParameters.PrimaryScreenWidth` или `MonitorFromWindow`. Не критично.

15. **`BackdropBlur` не сбрасывает `_radius` в Dispose** (`BackdropBlur.cs:93-104`): после Dispose `_radius` остаётся старым, `IsActive` false, но `Radius` врёт. Фикс: `_radius = 0` в Dispose.

**Итог**: главные причины симптомов — (а) OSD не скрывается повторно и не cloak'ится; (б) auto-hide таймер не перезапускается после drag и после MouseEnter; (в) BackdropBlur падает из-за отсутствия DispatcherQueue и оставляет прозрачный фон. Порядок фиксов: сначала OSD (cloak + повторный hide), затем auto-hide (restart on drag completed), затем BackdropBlur (DispatcherQueue), затем UpdateContent guard.
ГОТОВ К СДАЧЕ: НЕТ

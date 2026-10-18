# FrameGen — AMD FSR 3.1 Frame Generation для Unity HDRP

Пакет удваивает число кадров на экране генерацией промежуточных кадров AMD FSR 3.1 (аналитическая FG, работает
на видеокартах NVIDIA, AMD и Intel с DirectX 12). В комплекте:
- защита UI: интерфейс не двоится;
- пресеты для меню настроек;
- ровный вывод на мониторах без G-SYNC/FreeSync;
- снижение задержки через NVIDIA Reflex или AMD Anti-Lag 2.

## Требования

| Что | Требование |
|---|---|
| Unity | 6000.4, HDRP 17.4 |
| Платформа | Windows 10/11 x64, **Direct3D 12**, сборка игры (IL2CPP или Mono) |
| Редактор | API безопасно, но генерация не работает — проверять в собранной игре |
| Видеокарта игрока | любая с DX12 и Shader Model 6.2 (FSR 3.1); Reflex — NVIDIA с драйвером R455+; Anti-Lag 2 — Radeon RX 5000+ с Adrenalin 24.7.1+ |
| Камера | одна основная камера, рисующая в экран (`Camera.main` или `FrameGenCapture.TargetCamera`) |

Игроку ничего устанавливать не нужно: DLL плагина и FSR входят в пакет и копируются в сборку автоматически,
а Reflex и Anti-Lag 2 — часть драйверов видеокарты.

## 1. Установка

Package Manager → **+** → **Add package from tarball…** → `com.framegen.fsr3-<версия>.tgz`.
Или, если пакет лежит папкой: **Add package from disk…** → `package.json`.

Зависимости (ставятся сами): HDRP 17.4, uGUI 2.0. Input System не обязателен.

Unity 6 пишет в консоль «Package 'com.framegen.fsr3' has been installed without a signature»: так Unity помечает
любой пакет не из реестра Unity. На работу это не влияет.

## 2. Проверка проекта

**Edit → Project Settings → Frame Generation (FSR 3.1)** → раздел «Проверка проекта». Нужно:
- HDRP — активный render pipeline;
- motion vectors включены во всех HDRP-ассетах уровней качества;
- **Direct3D 12 первым** в Player Settings → Windows → Graphics APIs (кнопка «Поставить D3D12 первым»);
- DLL плагина на месте, импорт «только Windows x64».

Те же проверки выводятся предупреждениями в консоль перед каждой сборкой под Windows x64.

## 3. Всё работает сразу

После установки ничего вызывать не обязательно. В собранной игре после загрузки первой сцены пакет сам:
- перехватывает swapchain Unity;
- собирает глубину и векторы движения HDRP;
- включает пресет **Balanced** и снижение задержки.

На экране ничего своего не появляется.

Проверить: запустить сборку с `-fg-overlay` — в углу появится оверлей `N fps on screen (game M)`.

## 4. Меню настроек игры

```csharp
using FrameGen;

// Пункт «Генерация кадров»: Off / Quality / Balanced / Performance
foreach (FrameGenPreset p in FrameGenOptions.Presets)
    dropdown.options.Add(new Dropdown.OptionData(FrameGenOptions.PresetName(p)));   // подписи — через свою локализацию
dropdown.value = System.Array.IndexOf(FrameGenOptions.Presets, FrameGeneration.Preset);
dropdown.onValueChanged.AddListener(i => FrameGeneration.SetPreset(FrameGenOptions.Presets[i]));  // сохраняется само

// Пункт «Снижение задержки»: подпись и варианты зависят от видеокарты
FrameGenLatencyTech tech = FrameGeneration.LatencyTech;           // Reflex / AntiLag2 / None
label.text = FrameGenOptions.LowLatencyFeatureName(tech);         // "NVIDIA Reflex Low Latency" / "AMD Radeon Anti-Lag 2"
FrameGenLowLatency[] modes = FrameGenOptions.LowLatencyModes(tech);   // Boost — только у Reflex
latencyDropdown.onValueChanged.AddListener(i => FrameGeneration.SetLowLatency(modes[i]));

// Недоступно (редактор, не DX12, ...) — серый пункт с подсказкой
FrameGenStatus status = FrameGeneration.GetStatus();
dropdown.interactable = status.Available;
hint.text = FrameGenOptions.UnavailableText(status.UnavailableReason);

// Обновлять UI при любом изменении (в т.ч. из отладочного меню)
FrameGeneration.Changed += RefreshMenu;
```

Готовый пример — **Samples → Settings Menu** в Package Manager: компонент `FrameGenSettingsPanel`. Его можно
повесить на объект сцены, и он построит панель сам, или привязать к своим Dropdown/Toggle.

**Совет:** `LatencyTech` становится известен после создания swapchain (первый кадр игры). Если меню строится
раньше, обновите список задержки по `Changed` или при открытии меню.

## 5. События игры

| Ситуация | Вызов |
|---|---|
| Телепорт, смена камеры, катсцена, загрузка уровня без смены сцены | `FrameGeneration.ResetHistory()` — иначе один «размазанный» кадр (смена сцены обрабатывается сама) |
| Временно выключить генерацию (катсцена, видео) | `FrameGeneration.SetPreset(FrameGenPreset.Off, save: false)`, после — `SetPreset(выбор игрока, save: false)` |
| Игра хранит настройки сама | Project Settings → Save Player Choice = off; при старте `SetPreset(..., save: false)` и `SetLowLatency(..., save: false)` |
| Несколько камер | `FrameGenCapture.TargetCamera = mainCamera;` |
| Запуск не в первой сцене (например, после экрана лаунчера) | Project Settings → Auto Initialize = off; `FrameGeneration.Initialize()` в нужный момент |

## 6. Пресеты

| Пресет | Генерация | Мин. база (с FG) | Ровный вывод | Motion blur при FG |
|---|---|---|---|---|
| Off | — | — | — | как в сцене |
| Quality | вкл, без async compute | 60 | да | ×0,5 |
| Balanced (по умолчанию) | вкл, async compute | 45 | да | ×0,5 |
| Performance | вкл, async compute | 30 | нет (максимум кадров; ровно только с VRR) | ×0,5 |
| Custom | `FrameGeneration.SetCustomProfile(profile)` | | | |

- **«Мин. база»:** если игра с FG не держит минимум, генерация приостанавливается сама (`FrameGenStatus.AutoDisabled`)
  и возвращается, когда запас появится.
- **Ровный вывод:** база ограничивается долей частоты монитора (на 180 Гц — 45 → 90 на экране), чтобы каждый кадр
  держался на экране одинаково. На мониторе с G-SYNC/FreeSync можно выключить (`FrameGenProfile.baseRateCap = None`).
- **Motion blur ×0,5:** рекомендация для x2; для быстрой камеры лучше `Off` (`FrameGenProfile.motionBlur`).

## 7. UI

Не двоится только UI, который рисуется **после** кадра: uGUI **Screen Space — Overlay** (так делает большинство игр).
- **Screen Space — Camera и World Space** — часть сцены: FSR их интерполирует, при движении возможны двоения.
- **HDR-вывод** (HDRP HDR Output): HDRP сам смешивает UI с кадром, защита UI автоматически выключается.

## 8. Отладка

| Что | Как |
|---|---|
| Оверлей: fps игры и на экране, состояние FSR, задержка, пейсинг | `FrameGenDebugUI.OverlayVisible = true` или `-fg-overlay` |
| Тестовое меню (F10 — пресеты и отладка FSR, F8 — оверлей) | `FrameGenDebugUI.MenuEnabled = true` или `-fg-menu` |
| Только в Development Build | Project Settings → Debug UI In Development Builds Only |
| Лог плагина | `<Игра>_Data/Plugins/x86_64/FrameGenPlugin.log` |

Ключи командной строки (Project Settings → Command Line: Always / DevelopmentBuildsOnly / Never):
- **Выбор режима:**
  - `-fg-preset Off|Quality|Balanced|Performance`
  - `-fg-latency off|on|boost`
  - `-fg-pacing none|half|even`
  - `-fg-blur keep|half|off`
  - `-fg-min <fps>`
  - `-fg-ui on|off`
  - `-fg-async on|off`
- **Отладка FSR:**
  - `-fg-debug TearLines,DebugView,OnlyGenerated`
- **Замер A/B:**
  - `-fg-abtest <сек> [-fg-abmode latency|pacing]` — пишет в Player.log
- **Диагностика:**
  - `-fg-orbit` / `-fg-pan <град/с>`
  - `-fg-teleport x,y,z`
  - `-fg-diag-fps N`
  - `-fg-diag-off blur,fog,ssr,ao,dlss,taa`
  - `-fg-diag`

## 9. Ограничения и риски

- **Работает только в сборке Windows x64 на DirectX 12.** На D3D11/Vulkan и в редакторе генерации нет: API сообщает
  причину (`FrameGenStatus.UnavailableReason`).
- **Перехват swapchain.** Unity не даёт подставить свой swapchain, поэтому плагин перехватывает его создание
  (`UnityPluginLoad`, хук `IDXGIFactory`). Проверено на Unity 6000.4.4f1. После обновления Unity проверьте оверлей:
  там должно быть `swapchain INTERCEPTED`, `Unity==wrapper YES`.
- **Оверлеи сторонних программ** (Steam, Discord, RTSS, OBS) тоже перехватывают вывод — проверяйте с ними.
- **Античит:** перехват DXGI похож на работу оверлеев и читов. Для онлайн-игр с EAC/BattlEye согласуйте с поставщиком античита.
- **Одна камера**, рисующая в экран. Split-screen и несколько окон не поддерживаются.
- **HDR-мониторы:** передача HDR в FSR реализована, но на HDR-мониторе не проверялась.
- **AMD Anti-Lag 2:** проверена только последовательность вызовов (без видеокарты AMD). Задержку проверьте
  на Radeon: оверлей драйвера Alt+Shift+L.
- **Reflex с FSR FG** почти не снижает задержку: прокси FSR сам держит очередь кадров короткой. Без генерации Reflex
  снижает задержку примерно вдвое.

## 10. Лицензии и названия

Сторонние компоненты — `Third Party Notices.md` в пакете (AMD FSR, NVIDIA NVAPI, AMD Anti-Lag 2 — MIT). Сохраните эти
уведомления в разделе лицензий игры. Названия в меню — по рекомендациям правообладателей:
- «AMD FSR 3 Frame Generation» — [AMD FidelityFX naming guidelines](https://gpuopen.com/fidelityfx-naming-guidelines/);
- «NVIDIA Reflex Low Latency» — рекомендации NVIDIA.

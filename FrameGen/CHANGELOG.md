# Changelog

## [0.8.0] — 2026-09-24
Пакет для передачи разработчикам.
- Отладочный оверлей и тестовое меню больше не появляются сами: `FrameGenDebugUI.OverlayVisible` /
  `FrameGenDebugUI.MenuEnabled`, настройки проекта или ключи `-fg-overlay` / `-fg-menu`.
- Project Settings → Frame Generation (FSR 3.1): автозапуск, пресет и снижение задержки по умолчанию, хранение выбора
  игрока, отладочный UI, разрешение ключей командной строки; проверка проекта с кнопками исправления.
- Проверка перед сборкой под Windows x64 (HDRP, motion vectors, D3D12 первым, DLL и их импорт).
- API для меню игры: `FrameGeneration.GetStatus()` (`FrameGenStatus`: доступность и причина, fps игры и на экране,
  задержка, пейсинг), `FrameGenOptions` (списки и подписи пунктов), `FrameGeneration.SetLowLatency`, `Initialize`.
- Input System больше не обязателен (тестовое меню работает и со старым Input Manager).
- Пример `Samples~/SettingsMenu` — панель настроек на uGUI.
- Документация `Documentation~/FrameGen.md`, `Third Party Notices.md`.
- Внутренние классы (`FrameGenNative`, оверлей, меню, диагностика) закрыты от кода игры.
- Удалены `FrameGenBootstrap.AutoCreate / ShowOverlay / CreateMenu` и `FrameGeneration.DefaultPreset /
  DefaultLowLatency` — заменены настройками проекта.

## [0.7.0] — 2026-09-23
- AMD Anti-Lag 2; одна настройка `LowLatency` для Reflex и Anti-Lag 2 (API DLL v4).

## [0.6.0] — 2026-09-23
- NVIDIA Reflex (Sleep, маркеры, отчёт задержки, ограничитель), ровный вывод, motion blur при FG.

## [0.5.0] — 2026-09-23
- Первая версия: входы HDRP, HUD-less, пресеты, меню F10, оверлей F8, A/B-замер.

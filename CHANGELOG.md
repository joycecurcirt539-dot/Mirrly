# Changelog

## Mirrly v5.1.0 (2026-12-17)

Крупное обновление нативного движка, дизайна, трея, горячих клавиш и способа поставки для Windows.

### Нативный движок и зависимости

- Обновлена vendored-кодобаза `Genymobile/scrcpy` и `scrcpy-server` с `v3.3.3` до `v5.1` (`commit 3d624f8bab1295f3e8afc104296024128f62189a`).
- Нативный движок `Mirrly.Native.dll` переведён на `SDL3` и обновлённый многопоточный конвейер `sc_decoder` / `sc_demuxer` с сохранением C ABI из 13 экспортируемых функций.
- Вынесено чтение и распаковка `mirrly-runtime` для режима только для чтения (`C:\Program Files\Mirrly` -> fallback в `%LOCALAPPDATA%\Mirrly\MirrlyRuntime`), отключён `PublishReadyToRun` и `SingleFile` для исключения сбоев старта `0xC0000602` на чистых системах Windows 10/11.
- Обновлены скрипты сборки (`bootstrap-runtime-inputs.ps1`, `preflight-release.ps1`, `build-portable-release.ps1`, `build-installer-release.ps1`, `verify-release.ps1`) и CI/Release workflow GitHub Actions.

### Интерфейс, брендинг и системный трей

- Заменена иконка Mirrly на новый маскот во всех точках: `AppIcon.ico` (`16..256` px), шапка главного окна, виджет трея, установщик `Mirrly.Setup`, `docs/favicon.png` и встроенная растровая эмблема в центре всех QR-кодов (`MirrlyQrCodeRenderer` — Wi-Fi, CloudTips, Яндекс Чаевые, DaLink).
- Проведён полный редизайн тёмной палитры Obsidian-Slate (`#0A0D12`) + Cobalt (`#4DA3FF`) с кастомной верхней панелью, обновлённым акриловым окном трея без верхней белой полосы (`MirrlyWindowChromeHelper`) и компактной иерархией настроек.
- Добавлены монохромные иконки системного трея (`TrayIconMonoLight.ico`, `TrayIconMonoDark.ico` на `16..64` px) и настройка `tray.icon_style` в разделе `Настройки -> Окно` (`Цветная`, `Монохромная (авто по теме)`, `Монохромная белая`, `Монохромная тёмная`) с автоматической реакцией на смену темы панели задач Windows (`UISettings.ColorValuesChanged`).
- Полностью отключены системные всплывающие уведомления Windows и звуковые отклики; ошибки фиксируются на диск в `MirrlyRuntime/logs/errors.log`.
- Удалена отдельная вкладка «Логи» (`LogsPage`): управление журналом ошибок перенесено в `Настройки -> Расширенные`.

### Установщик, горячие клавиши и экосистема

- Добавлен графический установщик и деинсталлятор `Mirrly.Setup` (`Mirrly-Setup-win-x64.exe`, `.NET Framework 4.7.2` WPF) с проверкой ОС, свободного места и установкой `VC++ 2015-2022 x64` при отсутствии.
- Добавлены настраиваемые глобальные и оконные горячие клавиши (`MirrlyHotKeyConfig` / `MirrlyHotKeyService` в разделе `Настройки -> Ввод`) и пробуждение единственного запущенного экземпляра приложения.
- В раздел «Поддержка» добавлены стилизованные QR-коды для CloudTips, Яндекс Чаевых и DaLink, а также актуальный каталог проектов экосистемы MirrlyDev.
- Расширена база модульных тестов (`Mirrly.Tests` — 99 автоматических тестов в Release x64).

---

## Mirrly 2.1

- Репозиторий возвращён в full-source режим (`_dev/` + `_release/`).
- Публичная страница перенесена в каталог `docs/` для GitHub Pages.
- Настроена сборка `Mirrly-Portable-win-x64.zip` как release asset.

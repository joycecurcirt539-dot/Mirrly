<div align="center">

<img src="_dev/_app/Mirrly/Assets/SidebarLogoNav.png" alt="Mirrly Logo" width="160" />

# Mirrly для Windows

**Десктопное приложение (WinUI 3 / .NET 10) для вывода экрана Android на ПК и управления устройством по USB и Wi-Fi поверх нативного движка `Mirrly.Native.dll` (`scrcpy 5.1` + `SDL3` + `D3D11` + `WASAPI`)**

<br/>

[![Windows](https://img.shields.io/badge/Windows-10_1809%2B_%2F_11_(x64)-1E293B?logo=windows&logoColor=0078D6)](#2-системные-требования-и-совместимость)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-1E293B?logo=dotnet&logoColor=512BD4)](_dev/_app/Mirrly/Mirrly.csproj)
[![WinUI 3](https://img.shields.io/badge/UI-WinUI_3-1E293B?logo=windows&logoColor=005A9E)](https://learn.microsoft.com/windows/apps/winui/winui3/)
[![scrcpy 5.1](https://img.shields.io/badge/Engine-scrcpy_5.1_%2B_SDL3-1E293B?logo=android&logoColor=3DDC84)](https://github.com/Genymobile/scrcpy)
[![Render](https://img.shields.io/badge/Render-D3D11_%2B_WASAPI-1E293B)](#3-архитектура-и-нативный-движок)
<br/>
[![Release](https://img.shields.io/badge/Релиз-v5.1.0-1E293B?logo=github&logoColor=4DA3FF)](https://github.com/joycecurcirt539-dot/Mirrly/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/joycecurcirt539-dot/Mirrly/total?color=1E293B&logo=github&logoColor=0088CC)](https://github.com/joycecurcirt539-dot/Mirrly/releases)
[![Stars](https://img.shields.io/github/stars/joycecurcirt539-dot/Mirrly?color=1E293B&logo=github&logoColor=F5A623)](https://github.com/joycecurcirt539-dot/Mirrly/stargazers)
[![Closed Issues](https://img.shields.io/github/issues-closed/joycecurcirt539-dot/Mirrly?color=1E293B&logo=github&logoColor=28A745)](https://github.com/joycecurcirt539-dot/Mirrly/issues?q=is%3Aissue+is%3Aclosed)
[![Issues](https://img.shields.io/github/issues/joycecurcirt539-dot/Mirrly?color=1E293B&logo=github&logoColor=E53935)](https://github.com/joycecurcirt539-dot/Mirrly/issues)
<br/>
[![Telegram](https://img.shields.io/badge/Telegram-@WhyOKyHb-1E293B?logo=telegram&logoColor=26A5E4)](https://t.me/WhyOKyHb)
[![Delivery](https://img.shields.io/badge/Формат-Setup_%2B_Portable_x64-1E293B?logo=windows&logoColor=4DA3FF)](https://github.com/joycecurcirt539-dot/Mirrly/releases/latest)
[![Pages](https://img.shields.io/badge/Витрина-GitHub_Pages-1E293B)](https://joycecurcirt539-dot.github.io/Mirrly/)
[![Changelog](https://img.shields.io/badge/CHANGELOG-1E293B)](CHANGELOG.md)
[![License](https://img.shields.io/badge/GPLv3-1E293B)](LICENSE)

*Нативная трансляция экрана и звука Android без запуска консольных окон `scrcpy.exe`: встроенный `ADB`, QR-подключение Android 11+ с обновлённым маскотом, профили качества до 120 FPS, глобальные горячие клавиши, акриловый виджет в системном трее с монохромными иконками под тему Windows и отдельный установщик Windows.*

---

<h3>Поддержать разработку</h3>

Mirrly распространяется бесплатно и с открытым исходным кодом. Поддержать развитие проекта можно по СБП, банковской картой или через кошельки:

<br/>

[![CloudTips](https://img.shields.io/badge/CloudTips-СБП_%C2%B7_Mir_Pay-1E293B?style=for-the-badge&labelColor=0F172A&logo=contactlesspayment&logoColor=00E676)](https://pay.cloudtips.ru/p/e8c24aee)
&nbsp;
[![Яндекс Чаевые](https://img.shields.io/badge/Яндекс_Чаевые-СБП_%C2%B7_Яндекс_Пэй-1E293B?style=for-the-badge&labelColor=0F172A&logo=lightning&logoColor=FFCC00)](https://tips.yandex.ru/guest/payment/3754149)
&nbsp;
[![DaLink](https://img.shields.io/badge/DaLink-Карты_%C2%B7_Кошельки-1E293B?style=for-the-badge&labelColor=0F172A&logo=githubsponsors&logoColor=26A5E4)](https://dalink.to/cartneyzix)

---

</div>

## Оглавление

1. [Что такое Mirrly](#1-что-такое-mirrly)
2. [Системные требования и совместимость](#2-системные-требования-и-совместимость)
3. [Архитектура и нативный движок](#3-архитектура-и-нативный-движок)
4. [Ключевые возможности](#4-ключевые-возможности)
5. [Галерея интерфейса](#5-галерея-интерфейса)
6. [Установка и быстрый старт](#6-установка-и-быстрый-старт)
7. [Горячие клавиши и системный трей](#7-горячие-клавиши-и-системный-трей)
8. [Структура проекта и сборка из исходников](#8-структура-проекта-и-сборка-из-исходников)
9. [Проверка целостности (SHA-256)](#9-проверка-целостности-sha-256)
10. [Экосистема MirrlyDev](#10-экосистема-mirrlydev)
11. [Благодарности и лицензия](#11-благодарности-и-лицензия)

---

## 1. Что такое Mirrly

**Mirrly** — клиент для Windows на базе WinUI 3 и `.NET 10`, который выводит экран Android-смартфона на монитор и позволяет управлять телефоном мышью и клавиатурой без ввода консольных команд.

В отличие от ручного запуска `scrcpy.exe`, Mirrly объединяет все этапы работы в одном тёмном интерфейсе:
* встроенный встраиваемый C-движок **`Mirrly.Native.dll`** поверх **`Genymobile/scrcpy v5.1`**, **`SDL3`**, **`FFmpeg`**, **Direct3D 11** и **WASAPI**;
* автоматическое развёртывание и проверка хэшей `ADB` и `scrcpy-server` в каталог `MirrlyRuntime`;
* три готовых профиля качества («Баланс», «Макс. качество», «Низкая задержка») и синхронизация параметров с `mirrly-settings.ini`;
* два варианта поставки: графический установщик **`Mirrly-Setup-win-x64.exe`** и портативный архив **`Mirrly-Portable-win-x64.zip`**.

---

## 2. Системные требования и совместимость

| Параметр | Минимальное / рекомендуемое требование |
| :--- | :--- |
| **Операционная система** | **Windows 10 версии 1809 (сборка 17763) или новее** либо **Windows 11** |
| **Архитектура ПК** | Строго **64-bit (`x64`)** |
| **Версия Android** | **Android 11+** для беспроводной отладки и QR-сопряжения, **Android 5.0+** для USB |
| **Зависимости Windows** | `Microsoft Visual C++ 2015-2022 Redistributable (x64)` (при запуске `Mirrly-Setup` проверяется и ставится автоматически) |
| **Свободное место** | От **350 МБ** на диске |

> [!WARNING]
> **Windows 7, Windows 8, Windows 8.1 и 32-разрядная Windows (`x86`) не поддерживаются.** Приложение использует WinUI 3 (`Windows App SDK 1.8`) и `.NET 10`, требующие системные API не ниже Windows 10 1809 x64.

---

## 3. Архитектура и нативный движок

```text
+-----------------------------------------------------------------------------+
| Mirrly UI (WinUI 3 / .NET 10)                                               |
|  - Хаб (устройства, профили, встроенный предпросмотр, журнал запуска)       |
|  - Wi-Fi Хаб (QR QRCoder, mDNS-поиск, сопряжение по коду, смена порта)      |
|  - Устройства, Настройки (mirrly-settings.ini), Диагностика, Поддержка      |
|  - Акриловый виджет трея (ЛКМ / ПКМ), глобальные горячие клавиши           |
+--------------------------------------+--------------------------------------+
                                       | C ABI (13 экспортируемых функций)
                                       v
+-----------------------------------------------------------------------------+
| Mirrly.Native.dll (C11 + SDL3 + FFmpeg)                                     |
|  - sc_demuxer / sc_decoder (scrcpy 5.1) -> Direct3D 11 SwapChain            |
|  - Аудиопоток -> WASAPI AudioRenderer с выбором устройства и громкости       |
|  - Ввод мыши, клавиатуры и экранных кнопок (Назад / Домой / Недавние)       |
+--------------------------------------+--------------------------------------+
                                       | USB / Wi-Fi ADB (mirrly-runtime)
                                       v
+-----------------------------------------------------------------------------+
| Android-устройство (scrcpy-server v5.1)                                     |
+-----------------------------------------------------------------------------+
```

---

## 4. Ключевые возможности

* **USB и Wi-Fi без настройки окружения**: встроенные `ADB` и `scrcpy-server v5.1` разворачиваются и проверяются по SHA-256 при первом запуске; при установке в защищённую папку `Program Files` рабочее состояние автоматически размещается в `%LOCALAPPDATA%\Mirrly\MirrlyRuntime`.
* **QR-сопряжение и mDNS**: на экран «Wi-Fi Хаб» выводится стилизованный QR-код Android 11+ с новым маскотом Mirrly, а рядом доступны ручной ввод кода и быстрое переподключение по порту.
* **Три профиля запуска и нативные кодеки**:
  * `Баланс` — `H.264`, `60 FPS`, `10 Мбит/с`, `Opus 128K`
  * `Макс. качество` — `H.265`, `120 FPS`, `24 Мбит/с`, `FLAC`
  * `Низкая задержка` — `H.265`, `120 FPS`, `6 Мбит/с`, принудительный USB + `adb forward`
* **Встроенный или отдельный D3D11-предпросмотр**: вывод видео прямо внутри окна Хаба или в отдельном окне (`Безрамочное`, `Поверх всех окон`, `Растягивать на всё окно`, панель кнопок Android).
* **Спокойный интерфейс без лишнего шума**: кастомная тёмная верхняя панель, переключение скрытия IP и серийных номеров в один клик, нулевые всплывающие уведомления Windows и запись сбоев только в `MirrlyRuntime/logs/errors.log`.
* **Встроенная диагностика**: тестовые матрицы видео и звука с пошаговым выводом результата.

---

## 5. Галерея интерфейса

<div align="center">

<img src="docs/assets/release_v5_1_collage.png" alt="Обзор интерфейса Mirrly v5.1.0" width="960" />

<br/><br/>

| Рабочий хаб | Wi-Fi Хаб |
| :---: | :---: |
| <img src="screenshots/hub-overview.jpg" alt="Рабочий хаб Mirrly" width="460" /> | <img src="screenshots/wifi-hub.jpg" alt="Wi-Fi Хаб и QR-код" width="460" /> |
| **Устройства** | **Настройки (Окно и трей)** |
| <img src="screenshots/devices.jpg" alt="История устройств" width="460" /> | <img src="screenshots/settings.jpg" alt="Настройки окна и трея" width="460" /> |
| **Диагностика** | **Установщик и виджет трея (ЛКМ / ПКМ)** |
| <img src="screenshots/diagnostics.jpg" alt="Диагностика видео и звука" width="460" /> | <img src="screenshots/setup.jpg" alt="Установщик Mirrly.Setup" width="230" /> &nbsp; <img src="screenshots/tray-lmb.png" alt="Виджет трея ЛКМ" width="120" /> &nbsp; <img src="screenshots/tray-rmb.png" alt="Меню трея ПКМ" width="95" /> |

</div>

---

## 6. Установка и быстрый старт

На странице [Releases](https://github.com/joycecurcirt539-dot/Mirrly/releases/latest) доступны две готовые сборки:

1. **`Mirrly-Setup-win-x64.exe`** (рекомендуется для большинства пользователей) — графический установщик `.NET Framework 4.7.2`:
   * проверяет версию Windows, наличие `Visual C++ 2015-2022 x64` (при отсутствии умеет скачать и установить официально с `aka.ms/vs/17/release/vc_redist.x64.exe`) и свободное место;
   * устанавливает `Mirrly` в `C:\Program Files\Mirrly` или выбранную папку, создаёт ярлыки на рабочем столе и в меню «Пуск», при желании настраивает автозапуск и удаляется через стандартные настройки Windows или `Mirrly-Uninstall.exe`.
2. **`Mirrly-Portable-win-x64.zip`** — портативная сборка без установки в систему:
   * распакуйте архив в каталог с правом записи (например, `C:\Apps\Mirrly`) и запустите `Mirrly.exe`.

---

## 7. Горячие клавиши и системный трей

### Настраиваемые горячие клавиши (`Настройки -> Ввод`)

Каждое сочетание можно переопределить кликом по кнопке записи или отключить одной кнопкой:

| Действие | Сочетание по умолчанию | Область действия |
| :--- | :--- | :--- |
| Показать / свернуть Mirrly | `Ctrl+Alt+M` | Глобально |
| Запустить / остановить трансляцию | `Ctrl+Alt+S` | Глобально |
| Снимок экрана устройства | `Ctrl+Alt+P` | Глобально |
| Погасить / включить экран телефона | `Ctrl+Alt+O` | Глобально |
| Полный экран отдельного окна | `F11` | Окно трансляции |
| Закрепить окно поверх всех | `Ctrl+Alt+T` | Окно трансляции |

### Системный трей и монохромные иконки (`Настройки -> Окно`)

* **ЛКМ по иконке трея** открывает компактный акриловый виджет управления устройством и профилем; **ПКМ** — быстрое контекстное меню переходов.
* Параметр `tray.icon_style` («Иконка в трее») поддерживает четыре режима с мгновенным применением без перезапуска:
  * `Цветная` (`color`) — стандартная цветная иконка маскота;
  * `Монохромная (авто по теме)` (`mono-auto`) — автоматически переключает белую (`TrayIconMonoLight.ico`) и тёмную (`TrayIconMonoDark.ico`) иконки при смене темы панели задач Windows (`SystemUsesLightTheme`);
  * `Монохромная белая` (`mono-light`) / `Монохромная тёмная` (`mono-dark`).

---

## 8. Структура проекта и сборка из исходников

```text
_dev/
  _app/
    Mirrly/            # WinUI 3 (.NET 10) интерфейс, сервисы и ассеты
    Mirrly.Tests/      # 99 модульных тестов xUnit
  _bin/scrcpy/         # adb.exe, DLL ADB и scrcpy-server v5.1 (подтягиваются bootstrap-скриптом)
  _installer/
    Mirrly.Setup/      # Фирменный WPF-установщик и деинсталлятор (net472)
  _native/
    Mirrly.Native/     # Нативный C-движок (scrcpy 5.1 headless, SDL3, D3D11, WASAPI)
  _support/config/     # Дефолтные mirrly-settings.ini и scrcpy-settings.ini
  scripts/             # test-all.ps1, preflight-release.ps1, build-portable-release.ps1, build-installer-release.ps1, verify-release.ps1
  third_party/scrcpy/  # Исходники Genymobile/scrcpy v5.1
docs/                  # Публичная витрина (GitHub Pages), скриншоты и social_preview.png
screenshots/           # Актуальные скриншоты для README
```

Для локальной сборки требуются `.NET 10 SDK` и MSYS2 `mingw64` (`gcc`, `cmake`, `make`, `pkgconf`, `sdl3`, `ffmpeg`):

```powershell
# Полная проверка скриптов, приложения, 99 тестов и нативного движка
pwsh -NoProfile -ExecutionPolicy Bypass -File _dev/scripts/test-all.ps1 -Configuration Release

# Локальная сборка Portable ZIP и Setup EXE с генерацией SHA256SUMS.txt
pwsh -NoProfile -ExecutionPolicy Bypass -File _dev/scripts/build-portable-release.ps1 -Configuration Release
pwsh -NoProfile -ExecutionPolicy Bypass -File _dev/scripts/build-installer-release.ps1 -Configuration Release -SkipNativeRebuild
```

Для сборки только управляемого C#-слоя без пересборки нативного движка передайте `-SkipNative` (в `test-all.ps1`) и `-SkipNativeRebuild` (в скрипты сборки релиза).

---

## 9. Проверка целостности (SHA-256)

Перед использованием релизной сборки можно сверить контрольную сумму скачанного файла с `SHA256SUMS.txt`:

```powershell
Get-FileHash -Algorithm SHA256 .\Mirrly-Setup-win-x64.exe
Get-FileHash -Algorithm SHA256 .\Mirrly-Portable-win-x64.zip
```

Или запустить встроенный скрипт проверки из репозитория:

```powershell
pwsh -NoProfile -ExecutionPolicy Bypass -File _dev/scripts/verify-release.ps1 -ArchivePath _release/Mirrly-Setup-win-x64.exe -ExecutablePath _release/Mirrly-Setup-win-x64.exe -SkipAttestation
pwsh -NoProfile -ExecutionPolicy Bypass -File _dev/scripts/verify-release.ps1 -ArchivePath _release/Mirrly-Portable-win-x64.zip -SkipAttestation
```

---

## 10. Экосистема MirrlyDev

| Проект | Платформа | Назначение |
| :--- | :--- | :--- |
| **[Mirrly TG Proxy](https://github.com/joycecurcirt539-dot/Mirrly-TG-Proxy)** | Android 8.0+ | Локальный шлюз MTProto и SOCKS5 для Telegram без системного VPN, плюс WARP MASQUE и AmneziaWG |
| **[MirrlyGram](https://github.com/joycecurcirt539-dot/MirrlyGram)** | Android 6.0+ | Клиент Telegram на базе v13.2.2 со встроенным ядром `mirrlyengine`, историей правок и Яндекс Картами |
| **[Zapret Mirrly GUI](https://github.com/joycecurcirt539-dot/zapret-mirrly-gui)** | Windows 10/11 x64 | WinUI 3 интерфейс для `zapret2` (Flowseal v2.0.0) и прокси-движка `Mirrlyengine V6` |
| **[mirrlyengine](https://github.com/joycecurcirt539-dot/mirrlyengine)** | Android, Win, Linux, macOS, iOS | Кроссплатформенное прокси-ядро на Rust (`Tokio`, `rustls`, `ring`, `h2`) |
| **[MirrlyBench](https://github.com/joycecurcirt539-dot/MirrlyBench)** | Android + Win CLI | Изолированный стенд замера скорости, задержек `p50/p95/p99` и нагрузки на батарею |
| **[Портал MirrlyDev](https://joycecurcirt539-dot.github.io/Mirrly-TG-Proxy-Web/)** | Web | Единая витрина всех проектов, релизов и локальная проверка SHA-256 |

---

## 11. Благодарности и лицензия

* Upstream-основа протокола, сервера и декодера: [Genymobile/scrcpy (v5.1)](https://github.com/Genymobile/scrcpy)
* Разработка, интерфейс, установщик и нативный мост Mirrly: [joycecurcirt539-dot](https://github.com/joycecurcirt539-dot)
* Проект распространяется под лицензией **GPL-3.0** ([LICENSE](LICENSE)). Уведомления о сторонних компонентах приведены в [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

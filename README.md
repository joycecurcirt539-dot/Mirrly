# Mirrly

> **Mirrly 2.0** — portable Windows-приложение для Android screen mirroring и remote control через USB и Wi-Fi, с QR pairing, встроенным live preview, профилями качества и собственной продуктовой оболочкой.

[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011-0A63C9?style=for-the-badge)](https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v2.0)
[![Android 11+](https://img.shields.io/badge/Android-11%2B-2E8B57?style=for-the-badge)](https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v2.0)
[![Portable](https://img.shields.io/badge/Distribution-Portable-111827?style=for-the-badge)](https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v2.0)
[![Release 2.0](https://img.shields.io/badge/Release-2.0-B45309?style=for-the-badge)](https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v2.0)

[Скачать Mirrly 2.0](https://github.com/joycecurcirt539-dot/Mirrly/releases/tag/v2.0) | [Открыть Releases](https://github.com/joycecurcirt539-dot/Mirrly/releases) | [Список изменений 2.0](https://github.com/joycecurcirt539-dot/Mirrly/blob/main/CHANGELOG.md)

![Mirrly 2.0 Hero](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/hub-live-preview.png)

Mirrly уже не выглядит как ранняя оболочка над `scrcpy`. Текущий публичный образ проекта — это продуктовая витрина desktop-приложения, которое можно скачать, распаковать и использовать без ручной возни с командами `adb` и `scrcpy`.

## Что Такое Mirrly

Mirrly — это Windows desktop app для:

- Android screen mirroring на ПК
- Android remote control workflow
- подключения по USB
- Wireless ADB / ADB over Wi-Fi
- QR pairing и pairing code
- low-latency сценариев
- portable-формата без классического инсталлятора

Если коротко, Mirrly 2.0 — это уже не “технический билд для своих”, а продуктовый релизный слой с понятным интерфейсом, стабильной portable-структурой и визуально оформленным UX.

## Почему Это Уже Не Ранний Билд

- Проект вырос из ранней сборки в полноценную продуктовую упаковку.
- Интерфейс стал заметно взрослее, чище и лучше подходит для демонстрации.
- Витрина показывает реальные продуктовые сценарии, а не только “как вообще это запустить”.
- Появилось больше экранов, больше диагностического контекста и больше ощущения законченного desktop-продукта.
- Portable flow стал понятнее: скачать zip, распаковать, запустить.

## Что Есть В Версии 2.0

- единый portable-релиз для Windows 10/11 x64
- основной хаб устройства с профилями запуска
- встроенный live preview телефона внутри приложения
- отдельное окно телефона
- Wi-Fi Hub с QR pairing и pairing code flow
- Devices / Inventory экран для разбора подключений
- Settings с профилями и расширенными настройками
- Logs с нормальной витриной ошибок
- Diagnostics с matrix-проверками и живой превью-панелью
- продуктовые профили `Баланс`, `Максимальное качество`, `Низкая задержка`
- собственный Mirrly runtime в основном пользовательском пути

## Сравнение 1.2 И 2.0

| Было в 1.2 | Что есть в 2.0 |
| --- | --- |
| Ранний portable-билд | Полноценная продуктовая витрина |
| Базовый UX | Более зрелый desktop UX |
| Минимальная подача | Подача уровня готового продукта |
| USB / Wi-Fi как база | USB, Wi-Fi, QR pairing, pairing code, inventory |
| Меньше экранов | Hub, Wi-Fi Hub, Devices, Settings, Logs, Diagnostics |
| Ограниченная наблюдаемость | Логи, диагностика, live preview, отдельное окно телефона |
| Ранняя GitHub-страница | Showcase-only GitHub с релизами и скриншотами |

## Почему Mirrly Может Быть Нужен

- для Android screen mirroring на Windows без ручной командной рутины
- для remote control и повседневной работы с телефоном на ПК
- для демонстраций, презентаций и записи сценариев
- для QA, тестирования и debugging-сессий
- для low-latency и high-responsiveness кейсов
- для пользователей, которым нужен portable Windows app, а не набор разрозненных инструментов

## Скриншоты

| Хаб | Хаб С Живым Preview |
| --- | --- |
| [![Hub](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/hub-overview.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/hub-overview.png) | [![Hub With Live Preview](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/hub-live-preview.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/hub-live-preview.png) |
| Wi-Fi Хаб | Устройства |
| [![Wi-Fi Hub](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/wifi-hub.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/wifi-hub.png) | [![Devices](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/devices.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/devices.png) |
| Настройки | Диагностика |
| [![Settings](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/settings.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/settings.png) | [![Diagnostics](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/diagnostics.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/diagnostics.png) |
| Логи | Окно Телефона |
| [![Logs](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/logs.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/logs.png) | [![Phone Screen](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/phone-screen.png)](https://raw.githubusercontent.com/joycecurcirt539-dot/Mirrly/main/screenshots/phone-screen.png) |

Новый набор скриншотов уже показывает не ранний билд, а текущий product surface: основной хаб, live preview, Wi-Fi onboarding, inventory/devices, настройки, логи и diagnostics workflow.

## Скачать

Актуальный portable-релиз лежит во вкладке [Releases](https://github.com/joycecurcirt539-dot/Mirrly/releases).

Основной файл:

- `Mirrly-Portable-win-x64.zip`

## Быстрый Старт

1. Открой [Releases](https://github.com/joycecurcirt539-dot/Mirrly/releases).
2. Скачай `Mirrly-Portable-win-x64.zip`.
3. Распакуй архив в обычную папку на диске.
4. Запусти `Mirrly.exe`.
5. Выбери USB или Wi-Fi сценарий и стартуй нужный профиль.

## Временный Статус Исходного Кода

Исходный код Mirrly **временно закрыт**.

Это не означает, что проект заброшен или что код закрыт навсегда. Текущий этап — это переход между старой публичной структурой и новой внутренней архитектурой продукта.

Причины временного закрытия:

- внутренняя структура разработки сейчас активно перестраивается;
- идёт отделение продуктовой витрины от реальной dev-среды;
- кодовая база проходит дооформление, очистку и подготовку к более аккуратному публичному виду;
- часть внутренних материалов пока слишком сырая и техническая для открытой публикации.

Когда структура будет приведена в более чистый и стабильный вид, исходный код может быть открыт снова уже в подготовленном формате.

## Что Публично Есть В Этом Репозитории

Этот репозиторий теперь используется как:

- продуктовая страница Mirrly
- место для скриншотов
- канал публикации релизов
- публичная витрина проекта

Активная разработка при этом временно остаётся вне публичной кодовой части.

## Системные Требования

- Windows 10 или Windows 11 `x64`
- Android 11 или новее
- USB-кабель для проводного режима
- общая локальная сеть для Wi-Fi режима

## Поисковые Ключи

`android screen mirroring`, `android remote control windows`, `wireless adb`, `adb over wifi`, `qr pairing`, `phone screen on pc`, `scrcpy gui`, `portable windows app`, `low latency screen mirroring`, `android streaming`, `windows mirroring tool`

## Благодарности

Mirrly опирается на сильную upstream-основу:

- [scrcpy](https://scrcpy.dev/)
- [Genymobile/scrcpy](https://github.com/Genymobile/scrcpy)

Текущий автор Mirrly:

- [joycecurcirt539-dot](https://github.com/joycecurcirt539-dot)

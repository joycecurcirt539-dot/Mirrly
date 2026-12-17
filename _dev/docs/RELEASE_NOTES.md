# Mirrly win-x64 Release Notes

## Download

Скачайте `Mirrly-Portable-win-x64.zip` и `SHA256SUMS.txt` со страницы [GitHub Releases](https://github.com/joycecurcirt539-dot/Mirrly/releases).

## Install

1. Распакуйте архив в каталог с правами на запись.
2. Запустите `Mirrly.exe`.
3. Встроенный каталог `MirrlyRuntime` рядом с `Mirrly.exe` содержит `adb`, `scrcpy-server v5.1`, `Mirrly.Native.dll`, `SDL3.dll`, библиотеки FFmpeg и настройки по умолчанию.

## Highlights

- Vendored `scrcpy` и `scrcpy-server` обновлены до `v5.1`.
- Нативный движок `Mirrly.Native.dll` собран на базе `SDL3` с D3D11 SwapChain рендерингом и WASAPI аудио-выводом без внешнего процесса `scrcpy.exe`.
- Обновлённый тёмный интерфейс WinUI 3 (Obsidian-Slate + Cobalt): кастомный верхний заголовок, тёмное окно отдельного предпросмотра, меню в системном трее и 6 основных вкладок (`Хаб`, `Wi‑Fi Хаб`, `Устройства`, `Настройки`, `Диагностика`, `Поддержка`).
- Всплывающие уведомления Windows и звуковые отклики отключены.
- Отдельная вкладка логов убрана из меню; управление файлом `errors.log` доступно в `Настройки -> Расширенные`.

## Credits

- Upstream scrcpy: https://github.com/Genymobile/scrcpy
- Mirrly: https://github.com/joycecurcirt539-dot/Mirrly

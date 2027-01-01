# Карта файлов FancyADBMirror

Состояние на финальную сборку 1.1.0 (2026-12-26), Windows 10/11 x64. Документ описывает назначение файлов и каталогов и помогает отделить исходники от локальных и сгенерированных данных в репозитории [KirKap/FancyADBMirror](https://github.com/KirKap/FancyADBMirror).

По `.gitignore` в Git попадают **372 файла общим объёмом 14 550 949 байт (≈ 14,55 млн байт, 13,88 МиБ)**; всё остальное — локальные сборки, кэш .NET SDK, готовые бинарники и пользовательские данные. Точные цифры получаются подсчётом файлов, которые `git add .` добавляет в индекс.

## Правила публикации

| Классификация | Пути | Что делать |
| --- | --- | --- |
| Исходники и материалы | `src/` кроме `bin`/`obj`, `tests/` кроме `bin`/`obj`, `qa/`, `scripts/`, `design/`, `docs/`, `media/`, `packaging/` кроме перечисленного ниже, `DESIGN.md`, `README.md`, `LICENSE`, `.gitignore`, `.github/` | Хранить в Git |
| Готовые программы и архивы | `release/`, `packaging/dist/` | Не коммитить; прикладывать к GitHub Release |
| Локальные данные и секреты | `release/data/settings.json`, любые `settings.json`, `qa/.work/` | Никогда не публиковать |
| Загружаемый инструментарий и кэш | `packaging/.tools/`, `packaging/.cache/` | Не коммитить |
| Промежуточные результаты сборки и проверок | `packaging/.work/`, `packaging/verify/`, `qa/.work/`, `src/**/bin/`, `src/**/obj/`, `tests/**/bin/`, `tests/**/obj/`, `media/render/__pycache__/` | Не коммитить |

**Важно:** `release/` не является чистым артефактом. Там лежит `data/settings.json` с пользовательскими настройками (включая `LastSerial` — идентификатор или сетевой адрес последнего телефона). Не добавляйте `release/` в Git, не удаляйте и не перезаписывайте пользовательские файлы; `packaging\build-release.ps1` обновляет только управляемые файлы.

## Верхний уровень

| Файл | Назначение |
| --- | --- |
| `README.md` | Точка входа: бейджи, ссылка на релиз и скачивание, демонстрационное видео и скриншоты, зависимости ADB/scrcpy и автоустановка, локальная сборка `release\`, возможности (включая командную строку и геометрию окон), сборка, тесты, контрольные суммы, ограничения, лицензия. |
| `DESIGN.md` | Исходное утверждённое описание интерфейса: размеры, темы, состояния, локализация, трей, масштабирование. Визуальная спецификация командной строки — в `design/terminal/README.md`. |
| `.gitignore` | Исключает программы, архивы, кэши, сборочный мусор и пользовательские настройки. |
| `LICENSE` | KirKap No-Anthropic License 1.0 (`LicenseRef-KirKap-No-Anthropic-1.0`): source-available лицензия на основе MITNC-1.0 с исключением для Anthropic и пользователей её продуктов. |
| `.github/workflows/build.yml` | CI GitHub Actions: сборка WPF-приложения и запуск тестов Core на `windows-latest`. |
| `design/` | Макеты, эталонная графика, иконки и дизайн командной строки. |
| `docs/` | Документация для разработки, снимки работающего приложения. |
| `media/` | Исходники и готовый демонстрационный ролик. |
| `packaging/` | Воспроизводимая сборка и проверка переносимого релиза. |
| `qa/` | Существующие интеграционные сценарии, загрузчик, автозапуск, фокус и фикстуры устройств. Независимая QA-приёмка новых функций не завершена. |
| `release/` | Локальная готовая к запуску сборка. Не коммитить. |
| `scripts/` | Вспомогательные PowerShell-скрипты: иконка, проверки темы и трея, снимок окна, Win32/UIA. |
| `src/` | Исходники приложения и ядра. |
| `tests/` | Консольные тесты ядра. |

## `src/` — исходники

### `src/FancyADBMirror.App/` — WPF-интерфейс Windows

Проект собирается в `FancyADBMirror.exe` как self-contained single-file приложение. `bin/` и `obj/` — локальные результаты сборки (исключены из Git).

| Файл | Назначение |
| --- | --- |
| `FancyADBMirror.App.csproj` | Проект .NET 10 WPF, ресурсы (иконка, PNG трея), публикация. |
| `app.manifest` | Манифест Windows: DPI-awareness, совместимость, права. |
| `App.xaml`, `App.xaml.cs` | Точка входа WPF, тема, локализация, единственный экземпляр, автозапуск (`--autostart`), трей. |
| `MainWindow.xaml`, `MainWindow.xaml.cs` | Главное окно: карточка устройства, кнопка «Подключить» и выбор устройства, батарея, режим показа, запуск/остановка scrcpy, открытие командной строки, сохранение геометрии scrcpy. Стартовая высота 504 DIP. |
| `DevicePickerWindow.xaml`, `DevicePickerWindow.xaml.cs` | Выбор Online-устройства при нескольких подключённых устройствах: модель, Wi-Fi/USB, id, состояние; неготовые строки недоступны. |
| `TerminalWindow.xaml`, `TerminalWindow.xaml.cs` | Командная строка Android: окно 880 × 544 (минимум 480 × 320), вкладки «Вывод»/«Сохранённые», потоковый вывод, история, сохранённые команды, геометрия `TerminalPlacement`. |
| `SettingsWindow.xaml`, `SettingsWindow.xaml.cs` | Настройки: качество и управление, инструменты, «Окно и трей», тема, автозапуск, автоустановка. |
| `WifiWindow.xaml`, `WifiWindow.xaml.cs` | Подключение по Wi‑Fi: сопряжение и подключение Android 11+, ввод адреса, порта и кода. |
| `InstallWindow.xaml`, `InstallWindow.xaml.cs` | Подтверждение и выполнение автоустановки ADB/scrcpy: источники, папка установки, прогресс, отмена, ошибки, повтор. |
| `AutostartRegistry.cs` | Хранилище автозапуска в `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, значение `FancyADBMirror`. |
| `ConfirmWindow.xaml`, `ConfirmWindow.xaml.cs` | Диалог подтверждения (выход при активной трансляции, удаление сохранённой команды и др.). |
| `DetailsWindow.xaml`, `DetailsWindow.xaml.cs` | Дополнительные сведения об ошибках и состоянии. |
| `ThemeManager.cs` | Системная, светлая и тёмная темы; динамические кисти и реакция на смену темы Windows. |
| `TrayIcon.cs` | Значок трея, контекстное меню, двойной клик для возврата окна, выбор значка по теме панели задач. |
| `Themes/Styles.xaml` | Общие стили и шаблоны WPF для тем, включая тонкую полосу прокрутки `SlimScrollBarStyle` и рамки фокуса. |
| `Controls/AccessibleVisuals.cs` | Вспомогательные визуальные элементы для доступности. |
| `Controls/BatteryGlyph.cs` | Векторный индикатор батареи для разных состояний. |
| `Controls/BrandMark.cs` | Векторный фирменный знак приложения. |
| `Controls/ElidedTextBlock.cs` | Текст с многоточием для длинных названий и адресов. |
| `Controls/FocusInputMode.cs` | Различает мышь и клавиатуру: рамка фокуса показывается после клавиатурного ввода и не остаётся после клика мышью. |
| `Controls/LanguageButton.cs` | Кнопка выбора языка RU/EN в заголовке. |
| `Controls/PlaceholderTextBox.cs` | Поле ввода с подсказкой. |
| `Controls/ThemePicker.cs` | Выпадающий выбор темы. |
| `Helpers/LanguageMenu.cs` | Меню смены языка без перезапуска. |
| `Helpers/Motion.cs` | Умеренные анимации с учётом системных настроек. |
| `Helpers/ScrcpyWindowTracker.cs` | Отслеживание окна scrcpy по PID и сохранение его геометрии; чужие процессы не затрагиваются. |
| `Helpers/WindowHelper.cs` | Системная рамка и иконка окна, размеры клиентской области, мониторы и DPI, единая настройка заголовков. |
| `Assets/fancyadbmirror.ico` | Многоразмерная иконка приложения: 16, 20, 24, 32, 40, 48, 64, 128, 256 px. Собрана из `design/app-icon/`. |
| `Assets/Tray/dark-{16,20,24,32}.png` | Светлый контурный значок трея для тёмной панели задач. |
| `Assets/Tray/light-{16,20,24,32}.png` | Тёмный значок трея для светлой панели задач. |

### `src/FancyADBMirror.Core/` — кроссплатформенно-нейтральная логика

| Файл | Назначение |
| --- | --- |
| `FancyADBMirror.Core.csproj` | Библиотека классов .NET 10 без WPF-зависимостей. |
| `AdbClient.cs` | Асинхронные вызовы ADB: версия, список устройств, подключение и отключение Wi‑Fi, сопряжение, батарея, getprop. |
| `AdbModels.cs` | Модели устройств ADB и классификация транспорта `AdbTransport`: mDNS (`._adb-tls-connect._tcp`, `._adb._tcp`) и ручной `host:port` — Wi‑Fi, остальное — USB. |
| `AppSettings.cs` | Настройки: пути к инструментам, язык, тема, действие крестика, качество, режим, последнее устройство, `TerminalPlacement`, `ScrcpyPlacement`. |
| `Autostart.cs` | `AutostartService`: команда `--autostart`, идемпотентное включение/выключение, обновление устаревшего пути, только собственное значение. |
| `Battery.cs` | Разбор уровня и статуса батареи из `dumpsys battery`; независимая обработка процента и состояния зарядки. |
| `CommandHistory.cs` | История запусков на устройство: до 100 команд, объединение соседних дубликатов, исключение вероятных секретов, навигация с восстановлением черновика. |
| `DpapiProtector.cs` | Шифрование/расшифровка сохранённых команд через Windows DPAPI (CurrentUser) без UI. |
| `InputValidator.cs` | Проверка IP-адресов, портов, кодов и других входных данных. |
| `Localization.cs` | Строки интерфейса и сообщений на русском и английском. |
| `PhonePolicy.cs` | Правило одного подключения: пока телефон доступен, второе подключение не предлагается; выбор одного готового канала. |
| `ProcessRunner.cs` | Запуск процессов с таймаутами, передачей stdin и безопасным завершением. |
| `SavedCommandStore.cs` | Локальное хранилище сохранённых команд: `%LOCALAPPDATA%\FancyADBMirror\console\saved-commands.dat`, DPAPI CurrentUser, атомарная замена, без serial/вывода/сети. |
| `ScrcpyArguments.cs` | Аргументы scrcpy: serial, качество, `--no-control` в режиме просмотра, `--window-x/y/width/height` из `ScrcpyPlacement`. |
| `ScrcpySession.cs` | Жизненный цикл единственного процесса scrcpy, состояния запуска, остановки и ошибок. |
| `ShellCommand.cs` | Модель команды Android shell и её подготовка к выполнению. |
| `ShellCommandRunner.cs` | Выполнение строго `adb -s <serial> shell ...` без host shell: потоковые stdout/stderr, реальный код возврата, длительность, отмена, ошибки. |
| `SingleInstance.cs` | Один экземпляр приложения и возврат уже запущенного окна. |
| `TerminalOutputBuffer.cs` | Буфер вывода командной строки с лимитами (10 000 строк / 4 МиБ). |
| `ToolInstaller.cs` | Автоустановка ADB/scrcpy из официальных HTTPS-источников: прокси, таймауты, лимиты, отмена, безопасная распаковка, staging/backup, проверка версии и откат. |
| `ToolLocator.cs` | Поиск `adb.exe` и `scrcpy.exe` рядом с программой, в подпапках, `%LOCALAPPDATA%\FancyADBMirror\tools`, PATH и по сохранённым путям; проверка запуском и версией. |
| `WindowGeometry.cs` | `ScreenRect`, `MonitorArea`, `WindowPlacementSettings`, `WindowGeometry`: санитизация, clamp к рабочему монитору, восстановление позиции при смене DPI/отключении монитора. |

## `tests/` — тесты ядра

`tests/FancyADBMirror.Core.Tests/` — консольный проект без сторонних тест-фреймворков. Запуск: `dotnet run --project tests\FancyADBMirror.Core.Tests -c Release`.

| Файл | Назначение |
| --- | --- |
| `FancyADBMirror.Core.Tests.csproj` | Проект тестов. |
| `Program.cs` | Точка входа набора проверок, счётчик и код возврата. |
| `TestsRunner.cs` | Сценарии проверки ядра: устройства и транспорт, локализация, аргументы scrcpy, настройки, сессия, инструменты, автоустановка, автозапуск, терминал, история, сохранённые команды, геометрия окон. |
| `FakeTool.cs` | Подставной процесс для тестов без реальных ADB/scrcpy. |
| `LocalHttpServer.cs` | Локальный HTTP-сервер для тестов загрузчика без внешней сети. |

`bin/` и `obj/` исключены из Git. Финальный результат: **22 теста, 1596 проверок, 0 провалов**.

## `qa/` — существующие проверки и фикстуры

Независимая QA-приёмка новых функций (транспорт, выбор устройства, командная строка, сохранённые команды, геометрия окон, прокрутка) не завершена. В `qa/` остаются только реально существующие сценарии разделов 1–4 из [qa/README.md](../qa/README.md) и фикстуры устройств; заготовок для удалённой функции изображения модели нет.

| Файл | Назначение |
| --- | --- |
| `README.md` | Описание существующих проверок, ограничений и статуса независимой QA. |
| `run-integration.ps1` | Изолированная сборка Core и App в `qa/.work`, запуск harness и очистка. |
| `FakeTool/FakeTool.csproj`, `FakeTool/Program.cs` | Подставные `adb.exe`/`scrcpy.exe`: ответы ADB (включая mDNS и `host:port`), долгоживущий scrcpy, журнал аргументов. |
| `Integration/Integration.csproj`, `Integration/Program.cs` | Интеграционные проверки поведения ядра и приложения. |
| `Downloader/Downloader.csproj`, `Downloader/Program.cs` | Проверки загрузчика через локальный HTTP. |
| `Autostart/Autostart.csproj`, `Autostart/Program.cs` | Проверки автозапуска через подставное хранилище и временный тестовый подключ реестра. |
| `run-downloader.ps1`, `run-autostart.ps1`, `run-autostart-ui.ps1`, `run-ui-focus.ps1` | Скрипты запуска соответствующих проверок. |
| `fixtures/devices/*.json` | 10 наборов учебных устройств: `zero`, `one-usb`, `one-hostport`, `one-mdns`, `one-mdns-legacy`, `one-mdns-s24`, `one-redmi`, `one-unknown-model`, `multiple-online`, `multiple-mixed-states`. |

`qa/.work/` создаётся при запуске и исключён из Git.

## `scripts/` — вспомогательные средства

| Файл | Назначение |
| --- | --- |
| `make-icon.ps1` | Собирает `src/FancyADBMirror.App/Assets/fancyadbmirror.ico` из PNG в `design/app-icon/`. |
| `capture-window.ps1` | Снимок конкретного окна приложения для проверки интерфейса без захвата рабочего стола. |
| `verify-theme.ps1` | Проверка применения и сохранения темы, читаемости полей. |
| `verify-tray.ps1` | Проверка поведения трея: меню, двойной клик, возврат окна. |
| `win-ui.ps1` | Вспомогательные функции Win32/UIA для проверочных скриптов. |

## `design/` — макеты и графика

Дизайн-артефакты приняты до реализации; это эталоны, а не ресурсы, загружаемые приложением во время работы (встроенные копии иконок лежат в `src/FancyADBMirror.App/Assets/`). Отдельно `design/terminal/` — визуальная спецификация командной строки Android.

| Путь | Количество | Назначение |
| --- | ---: | --- |
| `FancyADBMirror-ru.svg`, `FancyADBMirror-en.svg` | 2 | Полные векторные листы интерфейса на русском и английском. |
| `*.png` в корне `design/` | 80 | Отдельные макеты экранов 1:1 (RU и EN с префиксом `en-`, светлая и тёмная темы, состояния и меню). |
| `app-icon/` | 17 | `master.svg`, 9 PNG (16–256 px), 6 SVG (16–48 px), `comparison.png`. |
| `tray/` | 18 | `{dark,light}-{16,20,24,32}.{png,svg}` и `proof.{png,svg}` — значки трея для тёмной и светлой панели задач. |
| `terminal/` | 50 | 24 пары SVG/PNG (по 24 файла каждого формата): `card-en-*`, `card-ru-*`, `terminal-empty/result/save/added/duplicate/delete/running/history-*`, `compact-result-*`, `compact-saved-*`; а также `README.md` с навигатором по состояниям и генератор `render.mjs`. |

Итого `design/`: **167 файлов, около 2,79 МБ**. Запуск `node render.mjs` в `design/terminal/` (Node.js 22+ и Edge на Windows) перерисовывает пары SVG/PNG; `--svg-only` — только SVG. Общие правки вносятся в генератор.

## `docs/` — документация и снимки

| Файл | Назначение |
| --- | --- |
| `PROJECT_FILES.md` | Этот документ. |
| `RELEASE_NOTES_1.1.0.md` | Текст описания GitHub Release v1.1.0: переключатель звука, проверка, ограничения, контрольные суммы. |
| `RELEASE_NOTES_1.0.0.md` | Текст описания GitHub Release v1.0.0 (архив). |
| `screenshots/*.png` | **64 снимка**: 45 снимков предыдущих проверок и 19 финальных снимков командной строки, карточки подключения и геометрии окон. Все данные учебные; данных реальных устройств и снимков удалённой функции изображения модели нет. |

Финальные снимки (`docs/screenshots/`, добавлены из финальных UI-прогонов):

- Карточка и командная строка: `main-console-card-light-ru.png`, `main-console-card-dark-en.png`, `terminal-running-light-ru.png`, `terminal-result-light-ru.png`, `terminal-saved-light-ru.png`, `terminal-history-light-ru.png`, `terminal-delete-confirm-light-ru.png`, `terminal-compact-result-dark-en.png`, `terminal-compact-saved-dark-en.png`, `terminal-min-480x320-dark-en.png`, `terminal-input-focused-light-ru.png`, `terminal-input-blurred-light-ru.png`.
- Окна, прокрутка и геометрия: `main-startup-empty-light-ru.png`, `main-startup-wifi-dark-en.png`, `main-scroll-min-light-ru.png`, `main-scroll-reduced-dark-en.png`, `terminal-clamped-visible-light-ru.png`, `terminal-reopened-light-ru.png`, `main-screen-open-light-ru.png`.

Снимки предыдущих проверок (45 файлов): главное окно (`main-ready-*`, `main-68-charging-light.png`, `session-next-view-dark-ru.png`), язык (`language-menu-ru-light.png`), тема (`theme-*`, `combobox-dark-ru.png`), настройки (`settings-*`), Wi‑Fi (`wifi-*`), трей (`tray-*`, `tray-restored-session-dark-ru.png`), инструменты и автоустановка (`missing-*`, `tools-ready-beside-en.png`, `install-*`), автозапуск (`autostart-*`).

## `media/` — демонстрационный ролик

| Файл | Назначение |
| --- | --- |
| `FancyADBMirror.mp4` | Финальное демо: **02:06, 1920 × 1080, H.264 High 4.2, 60/1 fps CFR, 7560 кадров, без звука, 7 053 845 байт**; SHA-256 `e1af12af5b9115a9b1f3a7552eeff9f1fb047b7b7739d917fd59b95049d120f9`. Снято на EXE версии 1.0.0 `55c32100…5621`. |
| `FancyADBMirror-preview.png` | Постер (предпросмотр) ролика: кадр `frames/04-live.png` (1920 × 1080, 240 662 байта); им начинается копия ролика, загруженная во встроенный плеер GitHub в README. |
| `DIRECTION.md` | Режиссёрский сценарий и тайминг, координаты SVG, требования к кадрам и кодированию. |
| `stage.svg`, `cursor.svg`, `tools-ok.svg`, `connect-ok.svg` | Векторные основы сцены, курсора и наложения состояний. |
| `frames/01-settings.png` … `frames/08-dark.png` | 8 контрольных кадров, извлечённых из готового MP4. |
| `record/Studio.cs`, `Studio.csproj`, `TestTool.cs`, `capture.ps1`, `compose.py`, `sheet.py`, `verify.py` | Стенд записи: приложение-студия, тестовый инструмент, захват кадров, сборка и проверка ролика. |
| `render/render.mjs`, `page.html`, `prepare_assets.py`, `scene.css`, `scene.js` | Покадровая сцена ролика и запуск headless Edge/Chromium с ffmpeg. |

Итого `media/`: **27 файлов, 9 279 504 байт** (≈ 8,9 МиБ). Ролик можно хранить в Git (меньше лимита GitHub 100 МБ на файл, Git LFS не нужен) или приложить к GitHub Release; личных данных он не содержит.

## `packaging/` — сборка и проверка релиза

| Файл | Назначение |
| --- | --- |
| `README.md` | Сценарий сборки, закреплённый SDK, изоляция, проверка ZIP и `release\`, финальные артефакты, ограничения. |
| `build-release.ps1` | Воспроизводимая сборка: чистая копия `src/` и `tests/`, закреплённый .NET SDK 10.0.405, изолированный NuGet-кэш, детерминированный ZIP в `dist/`, обновление `release/` только управляемыми файлами, сохранение пользовательских файлов. |
| `verify-release.ps1` | Проверка SHA-256, состава ZIP и `release/`, распаковка в путь с пробелами и кириллицей, изолированный запуск обеих копий EXE, отсутствие дочерних процессов/новых adb/scrcpy, сохранность настроек, `release\data\settings.json` и значения автозапуска `HKCU\...\Run\FancyADBMirror`. |
| `bootstrap/dotnet-install.ps1` | Официальный скрипт начальной загрузки .NET SDK закреплённой версии. |
| `assets/README.txt` | Инструкция RU/EN для ZIP и `release\README.txt`: запуск, подключение и выбор устройства, звук при показе экрана, командная строка, история и сохранённые команды, геометрия окон, зависимости, автоустановка, автозапуск. |
| `assets/THIRD-PARTY-NOTICES.txt` | Уведомление о лицензии .NET Runtime (MIT) внутри self-contained сборки. |
| `dist/FancyADBMirror-1.1.0-win-x64-portable.zip` | Готовый переносимый архив: **61 196 079 байт**, SHA-256 `9fc40f069f12cc45d8428effea0a721b54a6764de62a6f0e533039db4f5b3314`. Не коммитить — приложить к GitHub Release. |
| `dist/FancyADBMirror-1.1.0-win-x64-portable.zip.sha256` | Контрольная сумма архива. |

Служебные каталоги, **не публиковать**: `.tools/` (закреплённый .NET SDK), `.cache/` (изолированные NuGet и домашний каталог сборки), `.work/` (копии исходников, stage, publish, логи), `verify/` (`verify-result.txt` и песочница с распакованными копиями EXE и DLL).

В Git из `packaging/` идут только `README.md`, `build-release.ps1`, `verify-release.ps1`, `bootstrap/dotnet-install.ps1`, `assets/README.txt`, `assets/THIRD-PARTY-NOTICES.txt`.

## `release/` — готовая локальная сборка

Папка целиком исключена из Git, так как обновляется скриптом и содержит пользовательские данные. Для публикации берите ZIP из `packaging/dist/`.

| Файл | Назначение |
| --- | --- |
| `FancyADBMirror.exe` | Self-contained single-file приложение, **66 581 250 байт**, SHA-256 `e148037a161fff9c4b89bf74ab4483406c83d43fa30677e3d502a191ec06e072`; запуск без установки .NET; побайтно совпадает с EXE внутри ZIP. |
| `README.txt` | Инструкция RU/EN из `packaging/assets/README.txt` (17 666 байт, SHA-256 `0e59fb14b2597a79c9b7fe5dfb85e41a12c41bc321b32a081d04586ce763dcf7`). |
| `BUILD-INFO.txt` | Версия, среда сборки, SHA-256 EXE (395 байт). |
| `THIRD-PARTY-NOTICES.txt` | Уведомление о лицензии .NET Runtime (1 338 байт). |
| `data/settings.json` | **Локальные настройки пользователя, включая `LastSerial`. Не публиковать, не удалять без согласия.** Создаётся и изменяется при работе приложения. |

ADB (`adb.exe`) и scrcpy (`scrcpy.exe`) в комплект не входят и в репозиторий не добавляются. Пользователь может установить их из приложения в `%LOCALAPPDATA%\FancyADBMirror\tools` либо положить рядом с EXE/в `tools\`/указать путь/добавить в `PATH`.

## Факты для оформления релиза

- Версия: 1.1.0. Целевая платформа: Windows 10/11 x64.
- ZIP: `FancyADBMirror-1.1.0-win-x64-portable.zip`, **61 196 079 байт**, SHA-256 `9fc40f069f12cc45d8428effea0a721b54a6764de62a6f0e533039db4f5b3314`.
- EXE в `release/` и в ZIP: **66 581 250 байт**, SHA-256 `e148037a161fff9c4b89bf74ab4483406c83d43fa30677e3d502a191ec06e072`.
- README.txt внутри ZIP и в `release/`: **17 666 байт**, SHA-256 `0e59fb14b2597a79c9b7fe5dfb85e41a12c41bc321b32a081d04586ce763dcf7`.
- Звук: тумблер 80 × 36 справа от режима показа; по умолчанию `AudioEnabled=false` (`--no-audio`); Android 11+, на Android 10 и ниже только видео; реальное воспроизведение на телефоне в автоматической проверке не выполнялось.
- Видео (релиз v1.0.0): `media/FancyADBMirror.mp4`, **7 053 845 байт**, SHA-256 `e1af12af5b9115a9b1f3a7552eeff9f1fb047b7b7739d917fd59b95049d120f9`; 02:06, 1920 × 1080, H.264 High 4.2, 60/1 fps CFR, 7560 кадров, без звука; снято на EXE версии 1.0.0 `55c32100…5621`.
- Проверено: Core-тесты — 22 теста, 1596 проверок, 0 провалов; `packaging\verify-release.ps1` — PASS (извлечение ZIP в путь с пробелами и кириллицей, совпадение SHA-256 и EXE из ZIP с `release\`, изолированный запуск обеих копий без adb/scrcpy/дочерних процессов, без изменений `release\data\settings.json` и реальных настроек; значение автозапуска пользователя на время проверки отключалось и восстановлено без изменений; release-копия с `CloseAction=tray` скрылась в трей, завершён только собственный PID проверки).
- UI-smoke разработчика: переключатель звука (выкл/вкл, 648 × 504), широкая раскладка 830 × 563, узкая 480 × 720; терминал 79/79, геометрия окон 26/26, прокрутка 42/42, ui-focus 3/3. Это не независимая QA-приёмка.
- Реальное подключение телефона в автоматической проверке финальной сборки не использовалось; ранее пользователем подтверждены работа scrcpy, подключение по Wi‑Fi и чтение батареи.
- Публикация: GitHub-репозиторий [KirKap/FancyADBMirror](https://github.com/KirKap/FancyADBMirror), релиз v1.1.0 (ассеты: ZIP, `.sha256`); релиз v1.0.0 остаётся с роликом `FancyADBMirror.mp4`.
- Ограничения: EXE и ZIP не подписаны, возможен SmartScreen; для автоустановки ADB/scrcpy нужен интернет.
- Лицензия: KirKap No-Anthropic License 1.0 (`LICENSE`, `LicenseRef-KirKap-No-Anthropic-1.0`) — как в остальных репозиториях владельца.

# FancyADBMirror — упаковка портативного релиза Windows x64

Эта папка содержит воспроизводимый сценарий сборки и проверки портативного ZIP
`FancyADBMirror` для Windows x64. Исходники в `src/` и `tests/` только читаются:
все артефакты, кэши и временные файлы остаются внутри `packaging/`.

## Состав

| Путь | Назначение |
| --- | --- |
| `build-release.ps1` | Чистая копия исходников, тесты, self-contained single-file publish, детерминированный ZIP, обновление `release\`. |
| `verify-release.ps1` | Распаковка ZIP в путь с пробелами и кириллицей, проверка комплектности `release\`, изолированный запуск обеих копий exe, проверка отсутствия побочных эффектов. |
| `assets/README.txt` | Инструкция RU/EN по запуску, подключению и выбору устройства, командной строке Android (история, сохранённые команды), геометрии окон, зависимостям, автоустановке ADB/scrcpy и автозапуску; кладётся в архив и в `release\`. |
| `assets/THIRD-PARTY-NOTICES.txt` | Уведомление о лицензии .NET Runtime (MIT). |
| `bootstrap/dotnet-install.ps1` | Официальный скрипт установки закреплённого .NET SDK (10.0.405). |
| `dist/` | Готовый архив `FancyADBMirror-<версия>-win-x64-portable.zip` и его `.sha256`. |
| `../release/` | Готовая распакованная программа: `FancyADBMirror.exe`, `README.txt`, `BUILD-INFO.txt`, `THIRD-PARTY-NOTICES.txt` в корне папки. Обновляется сборкой автоматически. |
| `.tools/`, `.cache/`, `.work/`, `verify/` | Рабочие каталоги (SDK, NuGet-кэш, staging, логи, распаковка); в архив не входят. |

## Требования к машине сборки

- Windows x64, PowerShell 7 (`pwsh`) или Windows PowerShell 5.1+.
- Сеть при первом запуске: скачиваются .NET SDK 10.0.405 и runtime packs .NET 10 для
  self-contained публикации. Повторные сборки используют `packaging/.tools` и
  `packaging/.cache`. Системный .NET SDK и профиль пользователя не используются.

## Сборка

```powershell
pwsh -NoProfile -File packaging\build-release.ps1
```

Параметры: `-SdkVersion 10.0.405` (закреплённая версия SDK), `-SkipCoreTests`,
`-SourceRoot <путь>` (для диагностики; по умолчанию корень репозитория),
`-ReleaseDir <путь>` (по умолчанию `<корень репозитория>\release`).

Шаги:

1. Проверяет/устанавливает .NET SDK 10.0.405 в `packaging/.tools/dotnet`.
2. Копирует `src/` и `tests/` в `packaging/.work/stage`, исключая `bin`, `obj`,
   `.vs`, `data`, `node_modules`, `*.user`, `*.suo`.
3. Запускает `tests/FancyADBMirror.Core.Tests` из изолированной копии
   (без `-SkipCoreTests`).
4. Публикует `src/FancyADBMirror.App/FancyADBMirror.App.csproj`:
   `Release`, `win-x64`, `--self-contained true`, `PublishSingleFile=true`,
   `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=false`,
   `DebugType=None`, `Deterministic=true`, `ContinuousIntegrationBuild=true`,
   `PathMap` на staging-каталог, отключённые build-серверы и NuGet audit.
   Окружение: `DOTNET_ROOT`, `DOTNET_CLI_HOME`, `NUGET_PACKAGES`,
   `NUGET_HTTP_CACHE_PATH`, `NUGET_PLUGINS_CACHE_PATH`, `NUGET_SCRATCH` указывают
   внутрь `packaging/`; `DOTNET_MULTILEVEL_LOOKUP=0`.
5. Проверяет payload: нет `adb.exe`, `scrcpy.exe`, `AdbWinApi.dll`,
   `AdbWinUsbApi.dll`, `settings.json`, `*.pdb`, `*.log`, `*.user`; в бинарнике и
   текстах нет локальных путей сборки/профиля.
6. Добавляет `README.txt`, `THIRD-PARTY-NOTICES.txt` (UTF-8) и `BUILD-INFO.txt`
   (версия, RID, SDK, SHA-256 `FancyADBMirror.exe`; без метки времени).
7. Собирает `packaging/dist/FancyADBMirror-<версия>-win-x64-portable.zip`:
   корневая папка `FancyADBMirror/`, фиксированные дата/время записей
   (2026-01-01 UTC) и порядок файлов, уровень сжатия Optimal. Рядом пишется
   `<архив>.sha256`.
8. Обновляет распакованную версию в `release\`: копирует в корень только
   управляемые файлы (`FancyADBMirror.exe`, `README.txt`, `BUILD-INFO.txt`,
   `THIRD-PARTY-NOTICES.txt`) с перезаписью и сверкой SHA-256. Папка не очищается:
   `data\settings.json`, `data\`, `tools\`, `adb.exe`, `scrcpy.exe` и любые другие
   пользовательские файлы сохраняются; в лог выводится список сохранённых записей.

Если сборка или тесты падают, скрипт печатает ошибки, пишет полный лог в
`packaging/.work/logs/` и не оставляет старый архив в `dist/`.

## Проверка архива

```powershell
pwsh -NoProfile -File packaging\verify-release.ps1
```

Параметры: `-ZipPath <путь>` (по умолчанию самый свежий архив в `dist/`),
`-ReleaseDir <путь>` (по умолчанию `<корень репозитория>\release`),
`-AliveSeconds 5`, `-WindowTimeoutSeconds 30`.

Что проверяется:

- ZIP распаковывается в `packaging/verify/Распаковка тест/FancyADBMirror портативная`
  (пробелы и кириллица в пути), SHA-256 exe совпадает с `BUILD-INFO.txt`, SHA-256
  архива — с `.sha256`.
- Состав и гигиена payload, наличие RU/EN-инструкции и заметок о зависимостях.
- Комплектность `release\`: `FancyADBMirror.exe`, `README.txt`, `BUILD-INFO.txt`,
  `THIRD-PARTY-NOTICES.txt` лежат прямо в папке и побайтно совпадают с payload ZIP;
  посторонние файлы в `release\` допустимы (это пользовательские файлы/инструменты),
  перечисляются в отчёте и не изменяются.
- Запуск `FancyADBMirror.exe` (сначала из распакованного ZIP, затем из `release\`)
  с `PATH` только из `System32` (без `adb`, `scrcpy`, `dotnet`), перенаправленными
  `LOCALAPPDATA`, `APPDATA`, `USERPROFILE`, `HOME`, `TEMP`, `TMP` и извлечением
  single-file бандла в песочницу.
- Окно приложения появляется и отвечает; процесс живёт заданное время; не созданы
  дочерние процессы и новые процессы `adb`/`scrcpy`; в перенаправленном профиле не
  появился `settings.json`, а портативные `data\settings.json` рядом с exe (в ZIP и
  в `release\`) не созданы и не изменены.
- Реальные `src/FancyADBMirror.App/data/settings.json`,
  `%LOCALAPPDATA%\FancyADBMirror\settings.json` и `release\data\settings.json` до и
  после запуска идентичны (проверяются существование, размер, время изменения,
  SHA-256). Если в `release\data\settings.json` задано `"CloseAction": "tray"`,
  закрытие главного окна штатно скрывает приложение в трей; проверка фиксирует это
  и завершает только собственный PID.
- Значение автозапуска `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\FancyADBMirror`
  снимается до и после запусков и должно остаться неизменным. Если оно уже
  зарегистрировано на другой путь, запуск такой копии отклоняется, чтобы не
  перезаписать реальный автозапуск пользователя.
- Автоустановка ADB/scrcpy требует нажатия пользователя и доступа в интернет,
  поэтому в изолированной проверке запуска не выполняется; её покрывают тесты ядра
  (`ToolInstaller` на локальном HTTP-сервере).
- `verify-release.ps1` проверяет сборку, комплектность, запуск и отсутствие
  побочных эффектов; интерактивные сценарии (командная строка, сохранённые
  команды, перетаскивание окон, выбор устройства) им не прогоняются. Они покрыты
  тестами ядра и UI-smoke разработчика (терминал 79/79, геометрия 26/26,
  прокрутка 42/42, ui-focus 3/3); независимая QA-приёмка новых функций не
  завершена.
- Приложение должно само завершиться (код 0) в течение 10 с после закрытия
  главного окна; иначе это фиксируется как FAIL, а проверка завершает только
  собственный PID. Если `FancyADBMirror.exe` уже запущен, проверка останавливается
  и ничего не трогает; чужие процессы не закрываются.
- Результат дублируется в `packaging/verify/verify-result.txt`; код возврата 0 —
  PASS.

## Локальная сборка 1.1.2-net10.1
Проект переведён на .NET 10 LTS: все проекты (`src`, `tests`, `qa`, `media`) нацелены на `net10.0`/`net10.0-windows`, закреплённый SDK — 10.0.405. Поведение и интерфейс не менялись.
- `dist/FancyADBMirror-1.1.2-net10.1-win-x64-portable.zip` — 66 648 297 байт, SHA-256 `de35ee6bd6ca6481fde60b0e173b4ed8bc9bc1ae63d1f4f74fc80dbd4dc294c4` (рядом `.sha256`).
- `release/FancyADBMirror.exe` и `FancyADBMirror/FancyADBMirror.exe` в ZIP — 156 993 166 байт, SHA-256 `f68caafeacd2171a263aef00751172a416df0dc38a175c7f9c9e2acdad5d5978`.
- `release/README.txt` — 17 670 байт, SHA-256 `882393aec0bb54fbd9cc1c4ba950b5ba56321b203cdc79e269861a2e55f372bf`; `release/THIRD-PARTY-NOTICES.txt` — 1 339 байт, SHA-256 `c6eeb8555fe0f7016c4e492b96b1284f20a8caab65a8e0efe8ac7d1590f0b30f`; `release/BUILD-INFO.txt` — 406 байт, SHA-256 `409b582cc888e49a4e5784e2badf288bd2c17a7945ac1413ab9ec8abacde52b0`.
- `verify-release.ps1` — PASS: проверены ZIP, `BUILD-INFO.txt`, SHA-256 и запуск обеих копий (из ZIP и `release\`), настройки и автозапуск не изменены. Для запуска копии из ZIP значение автозапуска временно снималось и затем восстановлено без изменений.
[Подробный отчёт](../docs/RELEASE_NOTES_1.1.2-net10.1.md).

## Предыдущая локальная сборка 1.1.2-perf.1

Внутреннее сжатие EXE отключено для ускорения загрузки сборок .NET. Упаковка ZIP остаётся `Optimal`. Основная папка — `release\`. Временный каталог `release\perf\` больше не используется. Для обычной пересборки запускайте `build-release.ps1` без параметра `-ReleaseDir`.

[Состав архива, контрольные суммы, результаты проверок и порядок переноса](../docs/RELEASE_NOTES_1.1.2-perf.1.md).

## Архивные сведения о сборке 1.1.1

- `dist/FancyADBMirror-1.1.1-win-x64-portable.zip` — 61 196 071 байт, SHA-256 `ecb6c90617ad2a17b45f51c89b7c0f86c35989b3b2d0f8b79f5f8debb4454980` (рядом `.sha256`).
- `release/FancyADBMirror.exe` и `FancyADBMirror/FancyADBMirror.exe` в ZIP — 66 581 244 байта, SHA-256 `4268864bea60a77820fdeaa09e8cd29277e416a6b6a449b3b5da8c4aea87e5c2`.
- `release/README.txt` — 17 666 байт, SHA-256 `0e59fb14b2597a79c9b7fe5dfb85e41a12c41bc321b32a081d04586ce763dcf7` (тот же файл в ZIP).
- Проверены SHA-256 и совпадение файлов с `release\`. Запуск распакованной копии пропущен для сохранения пути автозагрузки. Проверки фокуса выполнены на `release\FancyADBMirror.exe`.

## Ограничения

- ADB и scrcpy остаются внешними зависимостями и в архив не входят.
- Требуется Windows 10/11 x64; Windows ARM и 32-битные системы не поддерживаются.
- Бинарники не подписаны сертификатом: возможен предупреждающий экран SmartScreen.
- Проверка не подключается к телефону, не открывает настройки приложения, не
  включает автозапуск и не запускает автоустановку инструментов; реальная
  трансляция экрана, загрузка ADB/scrcpy, командная строка и диалоги проверяются
  вручную или отдельными UI-прогонами разработчика.
- Воспроизводимость: при том же SDK и исходниках exe и ZIP детерминированы
  (одинаковый SHA-256 подтверждается повторной сборкой).

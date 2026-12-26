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
| `bootstrap/dotnet-install.ps1` | Официальный скрипт установки закреплённого .NET SDK (8.0.428). |
| `dist/` | Готовый архив `FancyADBMirror-<версия>-win-x64-portable.zip` и его `.sha256`. |
| `../release/` | Готовая распакованная программа: `FancyADBMirror.exe`, `README.txt`, `BUILD-INFO.txt`, `THIRD-PARTY-NOTICES.txt` в корне папки. Обновляется сборкой автоматически. |
| `.tools/`, `.cache/`, `.work/`, `verify/` | Рабочие каталоги (SDK, NuGet-кэш, staging, логи, распаковка); в архив не входят. |

## Требования к машине сборки

- Windows x64, PowerShell 7 (`pwsh`) или Windows PowerShell 5.1+.
- Сеть при первом запуске: скачиваются .NET SDK 8.0.428 и runtime packs для
  self-contained публикации. Повторные сборки используют `packaging/.tools` и
  `packaging/.cache`. Системный .NET SDK и профиль пользователя не используются.

## Сборка

```powershell
pwsh -NoProfile -File packaging\build-release.ps1
```

Параметры: `-SdkVersion 8.0.428` (закреплённая версия SDK), `-SkipCoreTests`,
`-SourceRoot <путь>` (для диагностики; по умолчанию корень репозитория),
`-ReleaseDir <путь>` (по умолчанию `<корень репозитория>\release`).

Шаги:

1. Проверяет/устанавливает .NET SDK 8.0.428 в `packaging/.tools/dotnet`.
2. Копирует `src/` и `tests/` в `packaging/.work/stage`, исключая `bin`, `obj`,
   `.vs`, `data`, `node_modules`, `*.user`, `*.suo`.
3. Запускает `tests/FancyADBMirror.Core.Tests` из изолированной копии
   (без `-SkipCoreTests`).
4. Публикует `src/FancyADBMirror.App/FancyADBMirror.App.csproj`:
   `Release`, `win-x64`, `--self-contained true`, `PublishSingleFile=true`,
   `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=true`,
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

## Финальные артефакты 1.1.0

- `dist/FancyADBMirror-1.1.0-win-x64-portable.zip` — 61 196 079 байт, SHA-256 `9fc40f069f12cc45d8428effea0a721b54a6764de62a6f0e533039db4f5b3314` (рядом `.sha256`). README внутри архива дополнен разделом о звуке; EXE пересобран с переключателем звука.
- `release/FancyADBMirror.exe` и `FancyADBMirror/FancyADBMirror.exe` в ZIP — 66 581 250 байт, SHA-256 `e148037a161fff9c4b89bf74ab4483406c83d43fa30677e3d502a191ec06e072`.
- `release/README.txt` — 17 666 байт, SHA-256 `0e59fb14b2597a79c9b7fe5dfb85e41a12c41bc321b32a081d04586ce763dcf7` (тот же файл в ZIP).
- `verify-release.ps1` на этом архиве — PASS; `release\data\settings.json` не изменён, значение автозапуска пользователя восстановлено без изменений.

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

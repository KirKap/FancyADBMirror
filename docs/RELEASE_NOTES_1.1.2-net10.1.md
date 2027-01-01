# FancyADBMirror 1.1.2-net10.1 — перевод на .NET 10 LTS

Дата: 2027-01-01 (МСК). Статус: собран, проверен, установлен локально в `release\` и опубликован в GitHub Releases: [v1.1.2-net10.1](https://github.com/KirKap/FancyADBMirror/releases/tag/v1.1.2-net10.1).

## Изменения

- Все проекты репозитория переведены с `net8.0`/`net8.0-windows` на `net10.0`/`net10.0-windows`: `src/FancyADBMirror.App`, `src/FancyADBMirror.Core`, `tests/FancyADBMirror.Core.Tests`, `qa/{Autostart,Downloader,FakeTool,Integration}`, `media/record/Studio`. В `Studio.csproj` обновлены `HintPath` на `net10.0-windows`.
- Закреплённый SDK в `packaging/build-release.ps1` и CI обновлён с 8.0.428 на 10.0.405 (актуальный LTS SDK из release-metadata 10.0). Официальный `packaging/bootstrap/dotnet-install.ps1` уже совпадает с актуальной версией с `https://dot.net/v1/dotnet-install.ps1` (SHA-256 `E8B873E1…A13D6`) и загружает SDK 10.0.405.
- Self-contained публикация сохраняет прежние параметры: `win-x64`, `--self-contained true`, `PublishSingleFile=true`, `IncludeNativeLibrariesForSelfExtract=true`, `EnableCompressionInSingleFile=false`, `Deterministic=true`; автоматически используются runtime packs .NET 10 (Microsoft.NETCore.App и Microsoft.WindowsDesktop.App).
- Обновлены пути выходных артефактов в QA/вспомогательных скриптах (`qa/run-*.ps1`, `scripts/verify-*.ps1`), поиск SDK (`dotnet10-sdk`, сообщение о 10.0.x), документация, `packaging/assets/README.txt`, `THIRD-PARTY-NOTICES.txt` и `BUILD-INFO.txt` (bundled .NET 10 runtime).
- Версия сборки: `1.1.2-net10.1` (`FancyADBMirror.App.csproj`). Поведение и интерфейс не менялись.

## Сборка

- Команда: `pwsh -NoProfile -File packaging\build-release.ps1` с изолированным SDK 10.0.405 в `packaging\.tools\dotnet`.
- Core-тесты: 1596 проверок, 0 ошибок, 0 сбоев.
- `packaging/dist/FancyADBMirror-1.1.2-net10.1-win-x64-portable.zip` — 66 648 297 байт, SHA-256 `de35ee6bd6ca6481fde60b0e173b4ed8bc9bc1ae63d1f4f74fc80dbd4dc294c4` (совпадает с `.sha256`).
- `release/FancyADBMirror.exe` и `FancyADBMirror/FancyADBMirror.exe` в ZIP — 156 993 166 байт, SHA-256 `f68caafeacd2171a263aef00751172a416df0dc38a175c7f9c9e2acdad5d5978`.
- `release/README.txt` — 17 670 байт, SHA-256 `882393aec0bb54fbd9cc1c4ba950b5ba56321b203cdc79e269861a2e55f372bf`; `release/THIRD-PARTY-NOTICES.txt` — 1 339 байт, SHA-256 `c6eeb8555fe0f7016c4e492b96b1284f20a8caab65a8e0efe8ac7d1590f0b30f`; `release/BUILD-INFO.txt` — 406 байт, SHA-256 `409b582cc888e49a4e5784e2badf288bd2c17a7945ac1413ab9ec8abacde52b0`.
- `release\data\settings.json` сохранён без изменений (445 байт, SHA-256 `8a4e8add7d676fc59c4431111d70b9bed913d4e033f33d1d30db9f3bd4f16c15`).

## Проверки

- `packaging/verify-release.ps1`: PASS. Проверены состав и гигиена payload, `BUILD-INFO.txt`, SHA-256 exe и ZIP, побайтное совпадение `release\` с ZIP, распаковка в путь с пробелами и кириллицей. Обе копии (`из ZIP` и `release\`) запущены изолированно без adb/scrcpy/dotnet: главное окно появляется и отвечает, процессов-потомков нет, настройки и автозапуск не изменены. Для запуска копии из ZIP значение автозапуска временно снималось и затем восстановлено без изменений; фоновый экземпляр возвращён с `--autostart`.
- Отдельно собраны на .NET 10: `src/FancyADBMirror.App`, `tests/FancyADBMirror.Core.Tests`, `media/record/Studio` и все четыре QA-проекта в изолированной копии (`FakeTool`, `Downloader`, `Integration`, `Autostart`).
- `FancyADBMirror.lnk` указывает на `release\FancyADBMirror.exe`, рабочая папка `release`, значок из exe, цель существует.

## Ограничения

- Реальная трансляция с телефоном, загрузка ADB/scrcpy и интерактивные UI-сценарии в этой проверке не выполнялись.
- Бинарники не подписаны; возможен предупреждение SmartScreen.
- QA-проекты в репозитории рассчитаны на запуск через `qa/run-*.ps1` в изолированной копии (относительные ссылки на `src`), поэтому проверялись в такой копии.

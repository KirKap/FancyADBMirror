# QA: независимые проверки FancyADBMirror

Зона QA: только `qa/`. Продукт (`src/`, `tests/`, `scripts/`, `packaging/`, `release/`, `docs/`) не изменяется.

Статус на финальной сборке 1.0.0: независимая QA-приёмка новых функций (транспорт ADB, выбор устройства, командная строка Android, геометрия окон, прокрутка) не завершена. Разделы 1–4 описывают только существующие сценарии и ранее выполненные по ним проверки; UI-smoke разработчика к независимой QA не относится.

## 1. Интеграционный тест запуска и обнаружения инструментов

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1 -KeepWork
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-integration.ps1 -RequireAppBuild
```

Скрипт делает свежий снимок `src/FancyADBMirror.Core`, `src/FancyADBMirror.App`, `qa/FakeTool`, `qa/Integration` в `qa/.work/run-.../src` (без `bin`/`obj`), собирает всё только там, запускает `Integration` с подставными `adb.exe`/`scrcpy.exe` и удаляет рабочую папку после успешного прогона (если не указан `-KeepWork`). Настоящий `%LOCALAPPDATA%\FancyADBMirror\settings.json` проверяется до/после.

### Основной сценарий

- `SettingsStore.ForApp` + `AppSettings`: изолированный портативный `settings.json`, `AdbPath`/`ScrcpyPath`, `LastSerial`, `ControlEnabled`.
- `ToolLocator.ResolveAsync`: находит подставные `adb.exe` (`ADB 1.0.41`) и `scrcpy.exe` (`scrcpy 5.1`).
- `AdbClient.ListDevicesAsync`: смешанный список USB + Wi-Fi + unauthorized, один USB, один Wi-Fi.
- Выбор serial (`PhonePolicy.Decide` + `LastSerial` + `ToScrcpyOptions`): конфликт без сохранённого serial, сохранённый USB/Wi-Fi serial, авто-выбор единственного устройства.
- `--no-control` только при `ControlEnabled=false`; проверяются фактические аргументы запущенного fake `scrcpy.exe`, `ADB`-переменная и отсутствие `--turn-screen-off`/`--stay-awake`.
- `ScrcpySession`: вторая сессия отклоняется в `Running` и в `Starting`; после `StopAsync` процесс завершён; повторный запуск создаёт новый живой процесс; утечек процессов нет.

### Изолированные сценарии обнаружения инструментов («чистый ПК»)

`PATH` подменяется на пустую изолированную папку `System32` внутри рабочей копии; `localToolsRoot` также передаётся изолированный, реальное пользовательское окружение и сеть не используются. Проверяется реальный `ToolLocator.ResolveAsync`/`AutoCandidates`:

- чистый ПК: нет `adb`/`scrcpy` — оба `NotFound`, версии пустые, ложного «готово» нет, `version` не запускается;
- доступен только один инструмент (в PATH или рядом с exe) — найден только он, второй остаётся `NotFound`;
- оба доступны через PATH — оба найдены, `version`/`--version` реально выполняются; `ScrcpySession` запускается с проверенными путями, а fake `scrcpy.exe` получает именно проверенный путь в `exe` и `ADB`;
- оба лежат рядом с копией exe и во всех поддерживаемых подпапках (`adb.exe`, `tools\adb.exe`, `tools\platform-tools\adb.exe`, `tools\scrcpy\adb.exe`, `platform-tools\adb.exe`, `scrcpy\adb.exe`; `scrcpy.exe`, `tools\scrcpy.exe`, `tools\scrcpy\scrcpy.exe`, `scrcpy\scrcpy.exe`);
- управляемая папка `%LOCALAPPDATA%\FancyADBMirror\tools`: `platform-tools\adb.exe` и `scrcpy\scrcpy.exe` находятся и проверяются по версии;
- сохранённый неверный путь: отсутствующий файл → `ManualFileMissing`; существующий неисполняемый файл → `ManualNotRunnable`; exe с падающим/пустым/мусорным выводом `version` → `ManualNotRunnable`; молчаливого fallback на валидный PATH нет;
- авто-поиск пропускает существующие, но нерабочие кандидаты (неисполняемый файл, падение `version`, мусорный вывод `version`) и находит валидный инструмент в PATH; если валидного нет — `NotFound`, без ложного «готово».

### Результат `run-integration.ps1`

- `FAKE_TOOL_BUILD: PASS`, `HARNESS_BUILD: PASS`, `APP_BUILD_ISOLATED: PASS`, `APP_EXE_CHECK: PASS (FancyADBMirror.exe)`.
- `INTEGRATION: PASS` — **109 проверок, 0 провалов**.
- `USER_SETTINGS_GUARD: PASS (unchanged)`.

## 2. UI-проверка рамки фокуса (реальный exe + UI Automation)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-ui-focus.ps1
```

Скрипт собирает изолированную копию `FancyADBMirror.App`, кладёт fake `adb.exe`/`scrcpy.exe` рядом с `FancyADBMirror.exe`, создаёт портативный `data/settings.json`, запускает реальный exe с изолированным `PATH` и пустым списком устройств. Через UI Automation находится `RefreshButton`, выполняется настоящий клик мышью с уводом курсора, затем нажатие Tab. Снимки окна делаются через `PrintWindow`; вокруг кнопки считаются пиксели цвета рамки фокуса (светлая тема `#006B64`, тёмная `#71DED0`).

Результат после исправления `FocusInputMode`:

- `UI_FOCUS: PASS` — 3 проверки, 0 провалов.
- После клика мышью рамка вокруг `RefreshButton` не появляется: 12 пикселей против 12 в базовой линии (delta 0).
- Tab переводит фокус на `LangButton` и рисует рамку (103 пикселя).
- `USER_SETTINGS_GUARD: PASS (unchanged)`.

Ограничение: UI-тест требует интерактивный рабочий стол и отсутствие другого запущенного экземпляра `FancyADBMirror` (single-instance mutex); при занятом экземпляре тест помечается SKIPPED. Проверяется репрезентативная кнопка `RefreshButton` и переход фокуса по Tab, не все элементы и диалоги. На версии с обновлённым `FocusInputMode`/`Styles.xaml` (13:40) тест пройден три раза подряд при свободном single-instance mutex: 3/3 PASS каждый раз, после Tab фокус переходит на `LangButton` и рамка видна (528 пикселей).

## 3. Загрузчик ADB/scrcpy (локальный HTTP 127.0.0.1, без внешней сети)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-downloader.ps1
```

`qa/Downloader` использует реальный `FancyADBMirror.Core.ToolInstaller`/`ToolLocator`, локальный TCP HTTP-сервер на `127.0.0.1` и подставные ZIP из `FakeTool`. Внешняя сеть не используется; официальные URL проверяются через перехватывающий `HttpMessageHandler` без реальных запросов. Реальные `%LOCALAPPDATA%\FancyADBMirror` (settings/tools) проверяются до/после.

Проверяемые сценарии:

- официальные адреса: `https://dl.google.com/android/repository/platform-tools-latest-windows.zip` и `https://api.github.com/repos/Genymobile/scrcpy/releases/latest`; при перехвате запрашиваются только HTTPS-адреса Google/GitHub, сторонние зеркала не используются; asset из metadata с чужим host (`evil.example`) отклоняется `ApiInvalid`, plain HTTP не-loopback отклоняется;
- отсутствуют оба инструмента: установка в изолированный `LOCALAPPDATA\FancyADBMirror\tools`, создаются только `platform-tools\adb.exe`, `scrcpy\scrcpy.exe`, `scrcpy-server` и runtime-файлы; после распаковки версии `ADB 1.0.41`/`scrcpy 5.1` подтверждаются `ToolLocator.ResolveAsync`; прогресс содержит `Downloading/Extracting/Verifying/Installing/Completed`;
- отсутствует только один: при существующем `adb` скачивается только `scrcpy`, существующий `adb.exe` не меняется;
- битый ручной путь (отсутствующий и неисполняемый файл): установка managed-инструментов проходит, ручной путь остаётся `ManualFileMissing`/`ManualNotRunnable` без молчаливого fallback; без ручного пути находятся managed-инструменты;
- отмена во время загрузки → `Cancelled`, ничего не установлено; обрыв/усечённый ответ → `Network`; 404 ZIP → `HttpStatus 404`; 404 API → `ApiUnavailable 404`;
- некорректный ZIP → `ArchiveInvalid`; path traversal `../evil.txt` и абсолютный `/abs-evil.txt` → `ArchiveUnsafe`, файлы не выходят за `tools`, временных папок нет;
- битый JSON/HTTP-asset/отсутствующий asset в release API → `ApiInvalid`/`ApiAssetMissing`;
- проверка версии после распаковки: exe с падающим `version` → `VerificationFailed`; при неудачном обновлении существующий `adb.exe` восстанавливается из backup и продолжает проходить проверку;
- повторный запуск загрузки после успешной установки и повтор после отмены проходят; временные `.staging-*`/`.backup-*` удаляются после каждого исхода;
- реальные пользовательские настройки и рабочая папка инструментов не изменены.

Результат: `DOWNLOADER_TESTS: PASS` — **70 проверок, 0 провалов**; `REAL_USER_DATA_GUARD: PASS (unchanged)`.

## 4. Автозапуск при входе в Windows

### 4.1. Логика и реестр (без записи в реальный HKCU Run)

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-autostart.ps1
```

`qa/Autostart` проверяет реальные `AutostartService` и `WindowsRunStore`:

- имя значения `FancyADBMirror`, аргумент `--autostart`, команда в кавычках: `"<полный путь>\FancyADBMirror.exe" --autostart` (пути с пробелами);
- `IsAutostartRequest` распознаёт `--autostart` без учёта регистра в любой позиции и отвергает другие аргументы;
- включение/выключение идемпотентно, чужие значения Run сохраняются;
- при перемещении exe устаревший путь определяется и обновляется `ApplyOnStartup`; удалённое вручную значение не восстанавливается; актуальное значение повторно не перезаписывается;
- ошибка записи не даёт ложного «включено», ошибка удаления не даёт ложного «выключено»;
- `WindowsRunStore` проверен на временном тестовом подключе `HKCU\Software\FancyADBMirrorQaTest\<guid>\Run` (REG_SZ, кавычки, `--autostart`, чужие значения, обновление пути, удаление); после теста тестовый подключ и корень удалены, реальное значение `HKCU\...\Run\FancyADBMirror` не изменялось.

Результат: `AUTOSTART_TESTS: PASS` — **39 проверок, 0 провалов**; `REAL_HKCU_RUN_GUARD: PASS (unchanged)`; временных ключей в реестре не осталось.

### 4.2. Запуск реального exe: окно, трей, единственный экземпляр

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File qa\run-autostart-ui.ps1
```

Скрипт собирает изолированную копию приложения с fake `adb.exe`/`scrcpy.exe` и портативным `settings.json`. Если реальное значение `HKCU\...\Run\FancyADBMirror` уже существует или запущен другой экземпляр, UI-тест помечается SKIPPED, чтобы не затронуть реальный реестр/окно.

Результат: `AUTOSTART_UI: PASS` — **15 проверок, 0 провалов**:

- обычный запуск показывает главное окно (UIA находит окно);
- второй обычный запуск быстро завершается, первый остаётся жив и видим;
- `--autostart`: процесс жив, видимого главного окна нет (`MainWindowHandle=0`, UIA не находит top-level окно, видимых окон 0), есть скрытое окно-хост трея (`WindowsForms10.Window...`), fake `adb devices` опрашивается — runtime работает скрыто;
- обычный второй запуск при скрытом autostart-экземпляре завершается быстро, а скрытый экземпляр показывает окно;
- `--autostart` при уже запущенном обычном экземпляре завершается быстро и не скрывает существующее окно;
- `REAL_HKCU_RUN_GUARD: PASS (unchanged)`, `REAL_USER_DATA_GUARD: PASS (unchanged)`.

Ограничение: UI-чекбокс автозапуска в Settings не нажимался, чтобы не писать в реальный HKCU Run; его привязка к `AutostartService`/`WindowsRunStore` проверяется косвенно через реальный код сервиса и временный тестовый подключ. Наличие значка в области уведомлений подтверждается скрытым окном-хостом трея и работой runtime, а не визуальным кликом по трею.

## История найденных дефектов (исправлены основным разработчиком)

1. `ToolLocator.GetVersionAsync` принимал любой вывод при exit code 0 (например, `hello from not-a-tool`) как готовый `adb`/`scrcpy`; исправлено проверкой формата версии, сейчас 109/109.
2. `ToolInstaller.ExtractRuntimeFiles` использовал `await` без `async` (CS4033) — сборка Core падала; исправлено, сейчас 70/70.
3. Рамка фокуса показывалась после клика мышью (`IsKeyboardFocused`); исправлено `FocusInputMode`, UI-тест 3/3.

## 5. Фикстуры устройств и статус независимой QA

- `qa/FakeTool`: поддержка mDNS/ручных serial, `adb -s <serial> shell getprop` (все свойства и один ключ), `adb -s <serial> shell dumpsys battery`.
- `qa/fixtures/devices/`: `zero`, `one-usb`, `one-mdns`, `one-mdns-legacy`, `one-hostport`, `multiple-online`, `multiple-mixed-states`, `one-unknown-model` — учебные данные для сценариев 0/1/несколько устройств.
- Независимые QA-прогоны новых функций (классификация транспорта, кнопка «Подключить» и выбор Online-устройства, командная строка, сохранённые команды, геометрия окон, прокрутка) не выполнялись. Для них нет утверждённых QA-сценариев и отчётов; результаты UI-smoke разработчика (терминал 79/79, геометрия 26/26, прокрутка 42/42, ui-focus 3/3) следует рассматривать только как проверку разработчика.
- В `qa/` нет заготовок для изображения модели: эта функция удалена из приложения.

## Ограничения

- Нет реального телефона, реального `adb.exe` и реального `scrcpy.exe`: проверяются формирование аргументов, выбор serial, жизненный цикл процесса, окружение `ADB`, обнаружение инструментов и установка подставных ZIP.
- Сеть не используется: локальный HTTP-сервер только `127.0.0.1`; официальные URL проверяются перехватывающим handler без реальных запросов.
- UI-тесты требуют интерактивный рабочий стол Windows и отсутствие другого экземпляра `FancyADBMirror`; `qa/.work` очищается после успешных прогонов.
- Сценарии разделов 1–4 относятся к ранее реализованным возможностям и не заменяют независимую приёмку финальной сборки 1.0.0.

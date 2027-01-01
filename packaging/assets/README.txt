FancyADBMirror — портативная сборка для Windows x64
===================================================

RU
--

Запуск
1. Полностью распакуйте архив в любую папку (пробелы и кириллица в пути допустимы).
2. Запустите FancyADBMirror.exe. Установка не требуется; .NET 10 (Windows Desktop,
   self-contained) уже включён в exe. Нужна Windows 10/11 x64.
3. Настройки: приложение сначала читает data\settings.json рядом с
   FancyADBMirror.exe, иначе %LOCALAPPDATA%\FancyADBMirror\settings.json. Файл
   настроек создаётся только после изменения настроек в самом приложении.

Подключение телефона
Транспорт определяется по ADB: Wi-Fi-отладка (mDNS-имена вида
._adb-tls-connect._tcp, ._adb._tcp и ручной адрес host:port) считается Wi-Fi,
обычное устройство ADB — USB. Отдельной кнопки «Подключить по Wi-Fi» в заголовке
нет. Если активного телефона нет, в карточке показываются строка заряда «—» и
кнопка «Подключить»: при нуле устройств открывается окно Wi-Fi, при нескольких —
окно выбора Online-устройства (модель, Wi-Fi/USB, идентификатор и состояние;
неготовые устройства недоступны). Единственное устройство выбирается
автоматически; уже выбранный телефон не заменяется другим; выбор сохраняется.
mDNS-устройство нельзя отключить или переподключить из карточки, для host:port
это доступно.

Звук при показе экрана
Справа от переключателя «С управлением» / «Только просмотр» находится компактная
кнопка-тумблер с динамиком и шкалой. По умолчанию звук выключен (перечёркнутый
динамик, пустая шкала): scrcpy запускается с --no-audio. Нажмите кнопку, чтобы
включить звук телефона: динамик и шкала выделяются акцентом, выбор сохраняется
в settings.json (AudioEnabled) и применяется при следующем открытии экрана;
текущий сеанс продолжается. Кнопка доступна с клавиатуры (Tab и пробел/Enter),
подсказка и состояние передаются экранному диктору, подписи переведены на RU/EN.
Передача звука работает на Android 11 и новее; на Android 11 экран телефона
должен быть разблокирован при запуске показа. На Android 10 и ниже scrcpy
автоматически показывает только видео. Приложения с защитой вывода (DRM) могут
передавать тишину; при включённом звуке он воспроизводится на компьютере, а не
на телефоне.

Командная строка Android
В карточке активного Online-телефона (в том числе во время показа scrcpy) есть
кнопка «Командная строка». Она открывает отдельное немодальное окно (один
экземпляр, не поверх всех окон), стартовый размер 880 × 544, минимум 480 × 320;
при сужении окна вкладки «Вывод»/«Сохранённые» перестраиваются. Команды
выполняются строго как adb -s <serial> shell ... без host shell, по одной, с
потоковым выводом stdout/stderr, реальным кодом возврата и длительностью.
Доступны отмена и обработка ошибок ADB, таймер, ограничение вывода (10 000 строк
или 4 МиБ), автопрокрутка с паузой при выделении текста, Ctrl+L, Ctrl+C, Ctrl+R
(история), предупреждение в режиме «Только просмотр», сброс при потере связи или
смене устройства.

История и сохранённые команды
История хранит до 100 последних запусков для каждого устройства в памяти до
выхода из приложения; ↑/↓ подставляют команду с восстановлением черновика,
соседние дубликаты объединяются, вероятные секреты в историю не попадают.
Звезда или Ctrl+S сохраняет команду в общий для пользователя Windows список:
локальный файл %LOCALAPPDATA%\FancyADBMirror\console\saved-commands.dat,
зашифрованный DPAPI (CurrentUser) и записываемый атомарно; serial, вывод и сеть
не используются. Список сохраняется после перезапуска, дубликаты не создаются.
Выбор из сохранённых (или Enter) только вставляет команду в поле ввода, запуск —
отдельным действием. Удаление требует подтверждения, отмена возвращает список;
Ctrl+Z возвращает черновик; ошибка записи не теряет прежний список.

Окна и геометрия
Окно командной строки и окно scrcpy сохраняют позицию, размер и состояние
«развёрнуто» в settings.json (поля TerminalPlacement и ScrcpyPlacement) и
восстанавливают их после закрытия/повторного открытия и перезапуска приложения.
При смене DPI или отключении монитора положение подгоняется к рабочему монитору.
scrcpy получает координаты и размеры окна (--window-x/y/width/height); его окно
отслеживается по PID, чужие процессы не затрагиваются. Главное окно стартует с
высотой 504 DIP без полосы прокрутки; при уменьшении высоты появляется тонкая
полоса прокрутки, а поле ввода командной строки остаётся полностью видимым.

Автоустановка ADB и scrcpy
Если adb.exe или scrcpy.exe не найдены, откройте настройки приложения и нажмите
«Установить автоматически». Приложение покажет список компонентов и запросит
подтверждение (без согласия ничего не загружается), затем скачает официальные
архивы: ADB (platform-tools) с dl.google.com и scrcpy для Windows x64 из последнего
официального релиза Genymobile/scrcpy на GitHub. Файлы устанавливаются только для
текущего пользователя в %LOCALAPPDATA%\FancyADBMirror\tools (platform-tools\ и
scrcpy\), после установки проверяются запуск и версия. Нужен доступ в интернет;
права администратора не требуются, системный PATH не изменяется. При ошибке
ранее работавшие инструменты не изменяются.

Зависимости (в архив не входят)
ADB (adb.exe из Android SDK Platform-Tools) и scrcpy (scrcpy.exe) — отдельные
сторонние программы. Помимо автоустановки их можно положить рядом с
FancyADBMirror.exe (adb.exe в корень или в tools\, tools\platform-tools\,
platform-tools\; scrcpy.exe в корень или в tools\, tools\scrcpy\, scrcpy\),
указать пути в настройках приложения или добавить в PATH. Без них приложение
запускается, но вывод экрана телефона недоступен.

Автозапуск
В настройках приложения можно включить «Запускать при входе в Windows».
Добавляется только собственная запись текущего пользователя в реестре:
HKCU\Software\Microsoft\Windows\CurrentVersion\Run, значение FancyADBMirror с
командой "<путь>\FancyADBMirror.exe" --autostart. Права администратора не нужны;
системный PATH и чужие записи автозапуска не изменяются. При входе в Windows
приложение стартует без главного окна, со значком в трее. Если папку с exe
переместили, путь автозапуска обновляется при следующем запуске; отключение
в настройках удаляет только эту запись. Действие кнопки закрытия окна (выход или
скрытие в трей) настраивается отдельно.

Состав архива
FancyADBMirror.exe — приложение (одним файлом, .NET 10 внутри);
README.txt — эта инструкция;
BUILD-INFO.txt — версия, SHA-256 FancyADBMirror.exe и параметры сборки;
THIRD-PARTY-NOTICES.txt — лицензия .NET Runtime (MIT).
В архиве нет пользовательских настроек, личных путей, adb/scrcpy и других
сторонних бинарников.

Проверка целостности
certutil -hashfile FancyADBMirror.exe SHA256
Сверьте результат со строкой FancyADBMirror.exe SHA256 в BUILD-INFO.txt.


EN
--

Running
1. Extract the whole archive to any folder (spaces and Cyrillic in the path are fine).
2. Run FancyADBMirror.exe. No installer is needed; the .NET 10 Windows Desktop
   runtime is bundled (self-contained). Requires Windows 10/11 x64.
3. Settings: the app reads data\settings.json next to FancyADBMirror.exe first,
   otherwise %LOCALAPPDATA%\FancyADBMirror\settings.json. The settings file is
   written only after you change settings in the app.

Connecting a phone
The transport is determined from ADB: Wi-Fi debugging (mDNS names such as
._adb-tls-connect._tcp, ._adb._tcp and a manual host:port address) counts as Wi-Fi,
a regular ADB device counts as USB. There is no "Connect via Wi-Fi" button in the
header. When no phone is active, the card shows the battery value "—" and a
"Connect" button: with zero devices it opens the Wi-Fi window, with several devices
it opens the Online device picker (model, Wi-Fi/USB, id and state; not-ready
devices are disabled). A single device is selected automatically; an already
selected phone is not replaced by another one; the choice is saved. An mDNS device
cannot be disconnected or reconnected from the card; a host:port device can.

Screen mirroring audio
To the right of the "With control" / "View only" switch is a compact toggle with a
speaker icon and a track. Audio is off by default (muted speaker, empty track):
scrcpy starts with --no-audio. Click the button to enable phone audio: the speaker
and track turn accent-colored, the choice is saved to settings.json
(AudioEnabled), and it applies the next time the screen is opened; the current
session continues. The toggle is keyboard accessible (Tab and Space/Enter), has a
tooltip and exposes its state to screen readers; labels are localized RU/EN.
Audio forwarding requires Android 11 or newer; on Android 11 the phone screen
must be unlocked when mirroring starts. On Android 10 and older scrcpy
automatically continues with video only. Apps with protected output (DRM) may
forward silence; with audio enabled, sound plays on the computer rather than the
phone.

Android command line
The card of an active Online phone (including while scrcpy is running) has a
"Command line" button. It opens a separate non-modal window (single instance, not
topmost), initial size 880 × 544, minimum 480 × 320; when narrowed, the
"Output"/"Saved" tabs reflow. Commands run strictly as adb -s <serial> shell ...
(no host shell), one at a time, with streamed stdout/stderr, the real exit code and
duration. Cancellation, ADB errors, a timer, output limits (10,000 lines or 4 MiB),
auto-scroll with pause while selecting text, Ctrl+L, Ctrl+C, Ctrl+R (history), a
warning in "View only" mode, and reset on connection loss or device change are
supported.

History and saved commands
History keeps up to 100 recent runs per device in memory until the app exits;
↑/↓ recall a command and restore the draft, consecutive duplicates are merged, and
likely secrets are not stored. The star or Ctrl+S saves a command to a per-Windows-
user list: the local file %LOCALAPPDATA%\FancyADBMirror\console\saved-commands.dat,
encrypted with DPAPI (CurrentUser) and written atomically; no serial, output or
network is used. The list survives restarts and does not create duplicates.
Selecting a saved command (or Enter) only inserts it into the input field; running
is a separate action. Deletion asks for confirmation, cancel keeps the list, Ctrl+Z
restores the draft, and a write error does not lose the previous list.

Windows and geometry
The command line window and the scrcpy window save position, size and the
maximized state in settings.json (TerminalPlacement and ScrcpyPlacement fields) and
restore them after closing/reopening and after an app restart. On DPI change or
when a monitor is disconnected, the position is clamped to the working monitor.
scrcpy receives window coordinates and size (--window-x/y/width/height); its
window is tracked by PID and foreign processes are not touched. The main window
starts 504 DIP high without a scrollbar; when its height is reduced, a slim
scrollbar appears and the command line input field stays fully visible.

Automatic installation of ADB and scrcpy
If adb.exe or scrcpy.exe is not found, open the app settings and click
"Install automatically". The app shows the components and asks for confirmation
(nothing is downloaded without your consent), then downloads the official
archives: ADB (platform-tools) from dl.google.com and scrcpy for Windows x64 from
the latest official Genymobile/scrcpy release on GitHub. Files are installed for
the current user only into %LOCALAPPDATA%\FancyADBMirror\tools (platform-tools\
and scrcpy\) and verified after installation. Internet access is required; no
administrator rights are needed and the system PATH is not changed. On failure,
previously working tools are left unchanged.

Dependencies (not included)
ADB (adb.exe from Android SDK Platform-Tools) and scrcpy (scrcpy.exe) are separate
third-party tools. Besides automatic installation, you can place them next to
FancyADBMirror.exe (adb.exe in the root or in tools\, tools\platform-tools\,
platform-tools\; scrcpy.exe in the root or in tools\, tools\scrcpy\, scrcpy\),
set their paths in the app settings, or add them to PATH. Without them the app
starts, but phone screen display is unavailable.

Launch at Windows sign-in
In the app settings you can enable "Launch at Windows sign-in". Only the app's own
entry for the current user is added to the registry:
HKCU\Software\Microsoft\Windows\CurrentVersion\Run, value FancyADBMirror with the
command "<path>\FancyADBMirror.exe" --autostart. No administrator rights are
needed; the system PATH and other startup entries are not changed. At sign-in the
app starts with a tray icon and without showing the main window. If you move the
folder with the exe, the startup path is updated on the next launch; disabling the
option removes only this value. The window close button action (exit or hide to
tray) is configured separately.

Archive contents
FancyADBMirror.exe — the application (single file, .NET 10 bundled);
README.txt — this guide;
BUILD-INFO.txt — version, FancyADBMirror.exe SHA-256 and build options;
THIRD-PARTY-NOTICES.txt — .NET Runtime license (MIT).
The archive contains no user settings, personal paths, adb/scrcpy or other
third-party binaries.

Integrity check
certutil -hashfile FancyADBMirror.exe SHA256
Compare the output with the FancyADBMirror.exe SHA256 line in BUILD-INFO.txt.

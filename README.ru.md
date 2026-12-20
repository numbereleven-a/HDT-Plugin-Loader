# HDT-Plugin-Loader

[**English**](README.md)

HDT-Plugin-Loader — лёгкий портативный лаунчер для [Hearthstone Deck Tracker](https://github.com/HearthSim/Hearthstone-Deck-Tracker), который возвращает поддержку плагинов в HDT 1.61+ после официального отключения системы плагинов 30 ноября 2026 года.

Предназначен для 64-битной версии HDT под Windows.

## Возможности

- Запускает старые плагины HDT без их перекомпиляции
- Возвращает пункт меню **`PLUGINS`** в верхнюю панель HDT со всеми подменю активных плагинов
- Встроенное окно **«Управление плагинами»** (вкл/выкл на лету, кнопка настроек каждого плагина, обновление списка, переход к логам)
- Восстанавливает удалённый API плагинов (`IPlugin`, `API.Core`, `API.GameEvents`, `PredamageInfo`, `ActionList`) через слой совместимости и кэшируемый рерайт ссылок
- Не требует прав администратора и не оставляет лишних процессов в фоне
- Автоматически переживает автообновления HDT (Velopack) и сам переподключает плагины после завершения обновления (с возможностью отмены или запуска без ожидания)
- Никак не вмешивается в `Hearthstone.exe`
- Читает стандартную папку `%APPDATA%\HearthstoneDeckTracker\Plugins` (плюс опциональную папку `Plugins` рядом с `HDT-Plugin-Loader.exe`) и сохраняет все старые конфиги плагинов
- Создание ярлыка на рабочем столе, автозапуск с Windows, опция автоперезапуска HDT и проверка обновлений на GitHub
- Русский и английский интерфейс

![Восстановленное меню PLUGINS в Hearthstone Deck Tracker](docs/plugins-menu.png)

## Проверенные плагины

Проверено в работе на HDT 1.61.3+ с оригинальными `.dll` без пересборки:

- [HDT-Show-CardStats](https://github.com/numbereleven-a/HDT-Show-CardStats) — увеличенные статы выбранного существа и оверлей сильнейшего существа (MVP) в Полях сражений
- [HDT-Highlight-Minion-Type](https://github.com/numbereleven-a/HDT-Highlight-Minion-Type) — подсветка выбранных типов существ в таверне Полей сражений
- [HDT-HistoryCombatSimulation](https://github.com/numbereleven-a/HDT-HistoryCombatSimulation) — история симуляций боёв Bob's Buddy и отслеживание аномалий
- [HDT-TurnWarning](https://github.com/numbereleven-a/HDT-TurnWarning) — уведомления о начале хода, фазы вербовки и боя при свёрнутом Hearthstone
- [HDT-OpponentMemory](https://github.com/numbereleven-a/HDT-OpponentMemory) — уровни таверны оппонентов, история встреч и урон прошлого боя
- [HDT-Show-Ping](https://github.com/numbereleven-a/HDT-Show-Ping) — оверлей задержки до сервера матча и региона Hearthstone

Другие старые плагины HDT, реализующие `IPlugin` и стандартный API HDT, также поддерживаются.

## Как это работает

HDT-Plugin-Loader запускает `HearthstoneDeckTracker.exe` через штатный механизм `.NET Framework AppDomainManager` и сразу закрывается.

1. Перед запуском лаунчер проверяет наличие крошечной библиотеки `HdtPluginBootstrap.dll` (~8 КБ) в папке `current\` HDT (если обновление Velopack заменило `current\`, файл автоматически кладётся заново).
2. В первую миллисекунду старта HDT bootstrap очищает переменные окружения запуска, чтобы встроенный апдейтер HDT и дочерние процессы их не унаследовали.
3. После инициализации HDT загружается `HdtPluginHost.dll`: ставит Harmony-хуки для восстановления `GameEvents`, перенаправляет ссылки старых плагинов на `HdtPluginApiShim.dll` (с локальным кэшем), загружает включённые плагины, добавляет меню `PLUGINS` в окно HDT и запускает цикл `OnUpdate()` (100 мс).

Состояние вкл/выкл плагинов хранится отдельно в `%APPDATA%\HearthstoneDeckTracker\hdt-plugin-loader.json` (файл `plugins.xml` самого HDT читается один раз при первом запуске и не изменяется).

## Установка

Скачайте последний релиз по ссылке:

https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest

1. Распакуйте все файлы из `.zip` архива в любую удобную папку (не отделяйте `HDT-Plugin-Loader.exe` от остальных `.dll`).
2. Положите `.dll` нужных плагинов в `%APPDATA%\HearthstoneDeckTracker\Plugins` (или в папку `Plugins` рядом с `HDT-Plugin-Loader.exe`).
3. Запустите `HDT-Plugin-Loader.exe` — он запустит Hearthstone Deck Tracker с поддержкой плагинов.
4. Откройте пункт **`PLUGINS`** в верхнем меню HDT для управления плагинами и их настройками.

Если Windows заблокировала скачанную `.dll` плагина, откройте её **Свойства** и нажмите **Разблокировать**.

## Настройка и использование

- **Управление плагинами внутри HDT:** `PLUGINS → Управление плагинами...`
- **Настройки лаунчера:** `PLUGINS → Настройки лаунчера...` внутри HDT, либо запуск `HDT-Plugin-Loader.exe` с зажатой клавишей **Shift**, либо команда `HDT-Plugin-Loader.exe --settings`.

Доступные настройки лаунчера:

- При открытии настроек лаунчер проверяет свою версию на GitHub. Нажмите «Проверить обновления» под названием лаунчера, чтобы повторить проверку. Если доступна новая версия, нажмите на её номер, чтобы открыть страницу релиза.
- Ссылка GitHub открывает репозиторий проекта. При наведении появляется QR-код.
- Кнопка «Поддержать» открывает способы поддержки через Boosty и Telegram Wallet.
- Создание ярлыка на рабочем столе (`HDT + Plugins`)
- Автозапуск HDT с плагинами при входе в Windows *(совет: отключите встроенный «Запускать с Windows» в настройках самого HDT, чтобы трекер не запускался без плагинов)*
- Автоматический перезапуск HDT, если он уже открыт без загрузчика
- Проверка обновлений HDT при быстром запуске и запуске из настроек (включена по умолчанию)
- Автоматическое переподключение плагинов после автообновления HDT (включено по умолчанию: если `Update.exe` запустился позже во время работы HDT, показывает окно с кнопками «Запустить без ожидания» и «Отмена»)
- Ручной выбор HDT. Можно выбрать EXE в корне установки или в папке `current`. После перехода со старой версии лаунчер сам найдёт рабочий EXE.
- Выбор языка (`Auto` / `Русский` / `English`)
- Полная очистка интеграции с HDT (отключает автозапуск и удаляет `HdtPluginBootstrap.dll`)

### Параметры командной строки

| Флаг | Действие |
| --- | --- |
| *(без флагов)* | Запустить HDT с плагинами (активирует окно, если уже запущен с плагинами; предложит перезапустить, если открыт без них) |
| `--settings` / `--ui` | Открыть окно настроек лаунчера |
| `--restart` | Перезапустить HDT с плагинами без запроса |
| `--manage` | Открыть окно «Управление плагинами» в запущенном HDT |
| `--wait-update` | Дождаться завершения `Update.exe` HDT и автоматически переподключить плагины |
| `--uninstall` | Отключить автозапуск лаунчера и удалить `HdtPluginBootstrap.dll` из папки HDT |

## Примечания и диагностика

- Требуется Windows x64 и 64-битный Hearthstone Deck Tracker (.NET Framework 4.7.2).
- Совместим с `HDT-HS-Reconnector` (не включайте одновременно дублирующие оверлеи, например `OpponentMemory` + «Прошлый Бой» или `ShowPing` + «Пинг и регион»).
- Лог работы пишется в `%LOCALAPPDATA%\HDT-Plugin-Loader\logs\host.log` (открывается кнопкой **«Лог»** в окне «Управление плагинами»).
- Для установок Velopack лаунчер проверяет SHA-256 пакета, применяет обновление через `Update.exe` и запускает HDT с плагинами. Можно пропустить обновление.
- Для старых установок Squirrel выберите «Скачать установщик», запустите официальный `HDT-Installer.exe`, затем закройте HDT и откройте лаунчер снова. Также можно продолжить без обновления.

## Сборка из исходников

Требуется .NET SDK (установленный HDT для сборки и модульных тестов не нужен):

```powershell
dotnet build HDT-Plugin-Loader.sln -c Release
dotnet test tests\HdtPluginLoader.Tests\HdtPluginLoader.Tests.csproj -c Release
powershell -ExecutionPolicy Bypass -File scripts\Build-Release.ps1 -Version 1.3
```

Для релизного ZIP скрипт берёт `0Harmony.dll` и `Mono.Cecil.dll` без локальных путей отладки из релиза проекта 1.1.1. При первом запуске он скачивает архив и сверяет SHA-256. Для сборки без скачивания передайте путь к этому архиву через `-DependencyArchive`. Скрипт запускает тесты с релизными DLL и проверяет состав и контрольные суммы файлов в итоговом ZIP.

## Скачать

[![GitHub Latest](https://img.shields.io/github/v/release/numbereleven-a/HDT-Plugin-Loader)](https://github.com/numbereleven-a/HDT-Plugin-Loader/releases/latest)
[![GitHub Downloads](https://img.shields.io/github/downloads/numbereleven-a/HDT-Plugin-Loader/total)](https://github.com/numbereleven-a/HDT-Plugin-Loader/releases)

## Лицензия

[MIT](LICENSE)

## ☕ Поддержать разработку

Если проект оказался полезен, вы можете поддержать его дальнейшее развитие.

- **Boosty** — [boosty.to/numbereleven](https://boosty.to/numbereleven)
- **Telegram Wallet** — USDT в сети TON

![QR-код кошелька TON](.github/assets/TON.png)

~~~
UQCPR4mSZ_FgQ54Ng-0pHg8ZuBA3OtPQFccw9CKCyFGWBPFU
~~~

Спасибо за поддержку!

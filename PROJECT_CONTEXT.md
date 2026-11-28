# APEX ChatD — карта проекта

APEX Chatd — приложение в трее Windows для чата собственного канала Twitch. Оно показывает сообщения в окне настроек, в оверлее поверх окон и в браузерном источнике OBS, умеет озвучивать их и удалять отдельные сообщения через Twitch. Оверлей, OBS и озвучивание включаются независимо. Пользовательские инструкции доступны в [README.ru.md](README.ru.md) и [README.md](README.md).

## Архитектура и путь сообщения

Приложение собирается из [TwitchChatAgent.csproj](TwitchChatAgent.csproj) на C# и .NET 10 для Windows. Интерфейс использует WPF, значок в трее — Windows Forms, OBS-сервер — ASP.NET Core, вывод звука — NAudio.

1. [App.xaml.cs](App.xaml.cs) ограничивает запуск одним экземпляром, обрабатывает аргументы запуска и создаёт `MainWindow`. [MainWindow.xaml.cs](MainWindow.xaml.cs) управляет жизненным циклом Twitch, оверлея, OBS и озвучивания.
2. [TwitchClient.cs](TwitchClient.cs) авторизует пользователя через OAuth Device Code, читает чат по EventSub WebSocket и передаёт `ChatMessage` в `MainWindow.Publish`. Кнопка «Тестовое сообщение» вызывает тот же `Publish`.
   При ручном входе `TwitchClient.SignInAsync` сначала получает код и ссылку от `id.twitch.tv`. Затем `MainWindow.SignInToTwitchAsync` открывает ссылку в браузере Windows и показывает под кодом подсказку с кнопками повторного открытия и копирования, пока приложение ждёт подтверждения Twitch.
3. `Publish` обновляет историю и список в окне (до 50 сообщений), передаёт снимок в `ObsServer.Update`, обновляет WPF-оверлей и вызывает `SpeechQueue.Add`. Затем `PluginManager.Publish` передаёт подписчикам SDK снимок сообщения с признаком тестового источника. Оба оверлея используют `ChatAppearance.VisibleMessages` для отбора видимых сообщений с учётом собственного оформления и срока показа.
4. Удаление сообщения из интерфейса и события очистки из Twitch сходятся в `MainWindow.RemoveChatMessages`. Этот путь обновляет локальные представления и убирает совпавшие сообщения из озвучивания, включая текущее.
5. Перед постановкой в очередь `SpeechTextFilter.Prepare` убирает ссылки, при необходимости эмоуты Twitch, а затем очищает текст от неподдерживаемых символов. Сообщения без букв и цифр или других числовых знаков пропускаются ещё до добавления имени автора. При включённом `RetrySpeech` синтез и ожидание между попытками ограничены одной минутой с начала первой попытки; уже начатое воспроизведение может завершиться после этого срока.
6. `SpeechQueue` выбирает случайный профиль из включённых голосов с доступным провайдером. Если включено закрепление, `SpeechQueue.Add` назначает голос по ID пользователя Twitch после фильтрации сообщения, а перед озвучиванием очередь читает актуальную привязку. Удаление привязки сказывается на следующих сообщениях: очередь не создаёт привязки повторно при воспроизведении уже принятых сообщений. Тестовые сообщения не имеют ID пользователя и не появляются в списке.

## Куда идти с задачей

| Задача | Точки входа |
| --- | --- |
| Авторизация, переподключение, статус трансляции, модерация | [TwitchClient.cs](TwitchClient.cs) и обработчики в [MainWindow.xaml.cs](MainWindow.xaml.cs). Удаление через Helix, входящие события чата и очистки через EventSub. |
| Текст и эмоуты Twitch | Модель `ChatMessage` в [TwitchClient.cs](TwitchClient.cs), разбор фрагментов в [ChatMessagePart.cs](ChatMessagePart.cs), привязка сообщения к строке WPF в [ChatText.cs](ChatText.cs), подготовка к озвучиванию в [SpeechTextFilter.cs](SpeechTextFilter.cs). |
| Экранный оверлей | [ChatOverlay.cs](ChatOverlay.cs) рисует сообщения. [ChatAppearance.cs](ChatAppearance.cs) содержит общие правила отображения. Положение, режим настройки и видимость по статусу трансляции связаны с [MainWindow.xaml.cs](MainWindow.xaml.cs). |
| Страница OBS, её оформление и фон | [ObsServer.cs](ObsServer.cs) содержит встроенные HTML/CSS/JS и HTTP-маршруты. Браузерный источник на том же ПК открывает `http://127.0.0.1:17891/chat` и опрашивает `/state`. [ObsMedia.cs](ObsMedia.cs) определяет поддерживаемые типы локального фона. |
| Переходы и постобработка OBS | [ObsAnimationEditor.cs](ObsAnimationEditor.cs), [ObsEffectsEditor.cs](ObsEffectsEditor.cs) и [ObsEffectSettings.cs](ObsEffectSettings.cs) задают настройки. Исходники рендера и переходов находятся в [WebEffects/](WebEffects/), вход для сборщика — [effects.js](WebEffects/effects.js). |
| Очередь, фильтры, горячие клавиши и звук | [SpeechQueue.cs](SpeechQueue.cs) фильтрует и ставит сообщения в очередь, выбирает профиль, запускает синтез и управляет воспроизведением. [QueueHotkeys.cs](QueueHotkeys.cs) обрабатывает глобальные сочетания. [MainWindow.PluginShortcuts.cs](MainWindow.PluginShortcuts.cs) добавляет в «Управление» команды запущенных плагинов и регистрирует их вместе со встроенными сочетаниями. [AudioOutputDevices.cs](AudioOutputDevices.cs) перечисляет устройства. Обработка питча и формант начинается в [SpeechVoiceTransform.cs](SpeechVoiceTransform.cs). |
| Профили голосов и провайдеры | [MainWindow.SpeechVoices.cs](MainWindow.SpeechVoices.cs), [SpeechVoiceEditor.xaml.cs](SpeechVoiceEditor.xaml.cs) и [SpeechVoiceProfile.cs](SpeechVoiceProfile.cs). Встроены Windows Speech, ElevenLabs и OpenAI-совместимый API. [ElevenLabsSpeechClient.cs](ElevenLabsSpeechClient.cs) загружает каталог аккаунта и синтезирует MP3. `SpeechQueue` разрешает расширения по ID провайдера и исключает из очереди профили с отсутствующим плагином. Старые профили Edge используют ID `apexchatd.edge-tts/edge`. |
| Окно настроек, темы, язык, трей и автозапуск | [MainWindow.xaml](MainWindow.xaml), [MainWindow.xaml.cs](MainWindow.xaml.cs), [Ui.cs](Ui.cs) для русского и английского интерфейса, [ThemeManager.cs](ThemeManager.cs) и [Themes/](Themes/) для темы приложения, [StartupRegistration.cs](StartupRegistration.cs) для автозапуска Windows. |
| Плагины | [PluginManager.cs](PluginManager.cs) читает и проверяет пакет, загружает отдельную сборку и управляет жизненным циклом. [MainWindow.Plugins.cs](MainWindow.Plugins.cs) добавляет вкладки, управляет установкой, перезапуском приложения, открытием общей папки плагинов и ручной проверкой версии. Контракты и сборка пакетов описаны в [Plugins/README.md](Plugins/README.md). |
| Установщик, обновления и откат | [GitHub Updater](Plugins/GitHubUpdater/UpdaterPlugin.cs) добавляет отдельную вкладку «Обновления». Его [клиент](Plugins/GitHubUpdater/GitHubUpdater.cs) выбирает релиз и проверяет размер, SHA-256 и версию установщика. [installer/APEXChatd.iss](installer/APEXChatd.iss) обслуживает установку, перезапуск и отметку предыдущей версии. |

## Данные и контракты

- [Settings.cs](Settings.cs) читает `%LOCALAPPDATA%\TwitchChatAgent\settings.json` и сохраняет его через временный файл. Там же мигрируют старые поля фильтра префиксов в `SpeechFilter`. При изменении настроек учитывай JSON предыдущих версий, в том числе отсутствие новых полей.
- `SpeechVoices[].Enabled` в `settings.json` хранит состояние галочки профиля. При загрузке старых настроек со случайным выбором все профили остаются включёнными; если случайный выбор был выключен, включается только прежний основной профиль (или первый, если основной не найден), а скрытое ранее закрепление остаётся неактивным.
- `SpeechVoiceAssignments` в `settings.json` хранит последнее отображаемое имя и ID профиля голоса по ID пользователя Twitch. [MainWindow.SpeechVoices.cs](MainWindow.SpeechVoices.cs) сохраняет изменения из очереди и списка на вкладке «Голоса». Удаление профиля убирает связанные записи. Пока профиль выключен или его провайдер недоступен, очередь выбирает другой включённый и доступный голос, сохраняя привязку.
- `DesktopTheme` и `ObsTheme` используют общую модель `ChatTheme`, но хранятся раздельно. `AppTheme` управляет темой окна настроек.
- В `%LOCALAPPDATA%\TwitchChatAgent\twitch.dat` лежит Twitch-сессия. Она и ключи голосовых профилей защищены Windows DPAPI с областью `CurrentUser`. Эти данные привязаны к профилю Windows. Для примеров и диагностики используй обезличенные настройки.
- ElevenLabs сохраняет в профиле `Provider: 3`, `Voice` (Voice ID), `Model` и `ProtectedApiKey`; прежние значения провайдеров 0–2 сохранены. Редактор загружает `/v2/voices` по кнопке с пагинацией и допускает ручной Voice ID. Синтез вызывает `/v1/text-to-speech/{voice_id}?output_format=mp3_44100_128` с заголовком `xi-api-key`, моделью и скоростью 0.7–1.2. Аудио проходит общий путь эффектов и вывода `SpeechQueue`, включая прослушивание примера. HTTP-запросы ограничены 60 секундами и учитывают отмену очереди/окна. Проверка без ключа и сетевых запросов: `dotnet run --project Tests/ElevenLabs/ElevenLabs.csproj`.
- OpenAI-совместимый профиль хранит необязательный `VoicesEndpoint` (по умолчанию пустой); прежние настройки не требуют миграции. [CompatibleTtsCatalog.cs](CompatibleTtsCatalog.cs) по кнопкам редактора загружает модели через `/v1/models`, голоса через `/v1/audio/voices` с переходом к `/v1/voices` только при HTTP 404/405/501 либо по явно заданному URL. Адреса выводятся из URL синтеза с сохранением префикса и query, ключ передаётся как Bearer. Поддерживаются массивы строк/объектов в корне, `voices`, `models` или `data`; ID берётся из `id`, `voice_id`/`model_id` или `name`. Для прямого API OpenAI список встроенных голосов берётся из документации и зависит от модели. Общий список моделей не гарантирует поддержку TTS. Ручной ввод сохраняется, отмена закрывает запросы, смена адреса/ключа очищает каталог и исключает устаревшие ответы. Тайм-аут загрузки — 30 секунд, лимит JSON — 4 МиБ. Проверка без сети: `dotnet run --project Tests/CompatibleTtsCatalog/CompatibleTtsCatalog.csproj`.
- Встроенный Twitch Client ID зарегистрирован как Public: Device Code Flow и обновление токенов не используют Client Secret. Переход на Client ID версии 1.20.22 требует повторного входа; `Settings.LoadTokens` игнорирует сессию другого Client ID.
- `TwitchClient` проверяет токен при подключении и по таймеру независимо от кадров чата. Обновление запускается за две минуты до истечения или при ответе Helix 401. Новая пара токенов сохраняется до проверки нового токена: при временном отказе проверки повторяется сама проверка. При отзыве подписки EventSub приложение проверяет текущий токен и заново подписывается на чат.
- При переносе EventSub-сессии по `session_reconnect` новый `session_welcome` может не содержать тайм-аут: тогда сохраняется прежнее значение. Некорректный welcome запускает переподключение через `IOException`. Журнал `%LOCALAPPDATA%\TwitchChatAgent\twitch-diagnostics.log` содержит этапы проверки/обновления токена, HTTP-коды и типы ошибок без токенов, аккаунтов и сообщений; при достижении 256 КиБ сохраняется одна предыдущая копия `.previous`. Проверка разбора welcome: `dotnet run --project Tests/TwitchSession/TwitchSession.csproj`.
- `ChatMessage` одновременно используется локальными потребителями и сериализуется для OBS. Служебные идентификаторы Twitch и признак модератора исключены из JSON через `JsonIgnore`. При изменении модели сверяй браузерный код в `ObsServer.cs` с формой `/state`.
- OBS-сервер слушает `127.0.0.1:17891`. `MainWindow.NewObsLink` добавляет к `/chat` случайный GUID во фрагменте `#`, который не передаётся серверу; HTTP-адрес остаётся постоянным. Старые ссылки с GUID после `?` также работают: сервер не использует query для выбора страницы. Оформление и сообщения обновляются через `/state` без замены ссылки в OBS. Сервер отдаёт выбранный фоновый файл по `/background/{id}`. Исходники WebGL-эффектов собираются в [Assets/obs-effects.js](Assets/obs-effects.js), который встраивается в сборку .NET. После изменения `WebEffects/` пересобери и включи в изменение этот пакет.

- Все пакеты плагинов лежат в `Plugins` рядом с EXE, независимо от способа установки. Состояние сохраняется в `%LOCALAPPDATA%\TwitchChatAgent\plugins.json` по имени каталога пакета, данные плагинов — в `%LOCALAPPDATA%\TwitchChatAgent\PluginData\<id>`. Назначения горячих клавиш хранятся в `settings.json` в `PluginHotkeys` по ключу `<id плагина>/<id команды>`. Менеджер сканирует только общую папку `Plugins`. Пакеты с действительной подписью включены по умолчанию; импорт ZIP сохраняет выключенное состояние до ручного включения. Явное выключение сохраняется при обновлении. Удалить можно любой плагин: файлы удаляются при перезапуске, затем запись состояния очищается. Установщик заменяет только каталоги поставляемых им плагинов в общей папке; остальные пакеты сохраняются. При первом запуске `PluginStorageMigration` копирует пакеты из `BundledPlugins` рядом с EXE и `%LOCALAPPDATA%\TwitchChatAgent\Plugins`, не заменяя уже установленные новые пакеты, и переносит ключи состояния `bundle/` и `user/`. Исходники и прежние ключи сохраняются для отката; маркер `Plugins/.legacy-migrated` предотвращает повторное восстановление удалённых плагинов. Проверка: `dotnet run --project Tests/PluginMigration/PluginMigration.csproj`. Настройки старого обновлятора переносятся при первом запуске GitHub Updater.

- [LocalizationCatalog.cs](LocalizationCatalog.cs) читает JSON-словари по коду языка. [Ui.cs](Ui.cs) загружает словари приложения из `Locales` рядом с EXE и из `%LOCALAPPDATA%\TwitchChatAgent\Locales`. Язык выбирается в шапке или в настройках и применяется при перезапуске. SDK 1.2 читает `Locales` из папки конкретного плагина для его интерфейса.

## Сборка и проверка

Из корня проекта в PowerShell с .NET 10 SDK на Windows:

```powershell
dotnet build TwitchChatAgent.csproj
dotnet run --project TwitchChatAgent.csproj
```

Пересборка пакета OBS с Node.js и npm:

```powershell
npm ci --prefix WebEffects
npm run build --prefix WebEffects
```

Сборка установщика с Inno Setup 6:

```powershell
.\installer\build.ps1 -Compiler "C:\Program Files (x86)\Inno Setup 6\ISCC.exe"
```

Скрипт публикует self-contained `win-x64` во временный каталог сборки в `bin/PluginPackages` и записывает установщик и portable ZIP в `bin/Setup`. Без параметров он собирает вариант без Edge TTS с прежним именем `-x64.exe`. Для варианта с Edge TTS передай подписанный ZIP через `-EdgePluginZip`. [Import-EdgePlugin.ps1](installer/Import-EdgePlugin.ps1) проверяет подпись, хеши файлов и совместимость с API. Имя установщика с Edge TTS заканчивается на `-edge-tts-x64.exe`. Установка плагина выбирается флажком, включённым по умолчанию при первой установке.

[CI](.github/workflows/ci.yml) собирает оба варианта. Сборка с Edge TTS скачивает ZIP последнего стабильного релиза из [репозитория плагина](https://github.com/Tor-del/APEX-ChatD-Plugin-EdgeTTS/releases/latest). [Публикация](.github/workflows/release.yml) запускается тегом `v<версия>` из `TwitchChatAgent.csproj` и прикрепляет два установщика и два соответствующих portable ZIP к одному релизу. В релизной сборке секрет `APEXCHATD_PLUGIN_SIGNING_KEY` подписывает GitHub Updater. Edge TTS подписывает его собственный workflow. Оба пакета проверяются по [открытому ключу приложения](Assets/plugin-approval-public.pem). Inno Setup и portable ZIP записывают вариант в `installer-variant.txt`, по которому GitHub Updater выбирает установщик при следующем обновлении.

Для быстрой ручной проверки включи нужные модули и нажми «Тестовое сообщение». Проверь список, экранный оверлей, страницу OBS и очередь озвучивания по затронутому сценарию. Для визуальной проверки постэффектов нужен браузерный источник с WebGL 2. Авторизацию, события Twitch и модерацию проверяй с подключённым каналом.

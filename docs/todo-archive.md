# Архив выполненных задач и журнал передачи

Сюда переносятся задачи из `TODO.md` после слияния в `main` (одна строка = одна задача) и короткие записи передачи смены между агентами.

## Сделано

| # | Дата | Кто | Коммит | Кратко |
|---|------|-----|--------|--------|
| B1 | 2026-12-12 | qualia | `dc3a1ab` | Карточка агента в `Panels.cs`: вертикальный layout + полная ширина URL + `WrapPanel` кнопок (группа A) |
| B2 | 2026-12-12 | surething + qualia | `dc3a1ab` | `RenameAgent`, `ApplyRenames` с `was`, `RenameOAuthAgents`, inline-кнопка «Переименовать», 5 тестов `TeamRenameTests` (группа A) |
| B3 | 2026-12-12 | qualia | `dc3a1ab` | Автосинхронизация `Joined`-агентов в `draft` и защита несохранённых правок в `Panels.cs` (группа A) |
| B4 | 2026-12-12 | qualia | `dc3a1ab` | Убран `Loc.T` для имён агентов в `Panels.cs`, `LivePane.cs`, `Feed.cs` (группа A) |
| B5 | 2026-12-12 | qualia | `dc3a1ab` | Разделение чатов (`InMsg.ChatId`, `ActiveChatId`, `EmitToChat`, `OutputEmitter`, `unread`-бейджи Desktop/Web), 4 теста `ChatRoutingTests` (87/87 ok, группа A) |
| B6 | 2026-12-12 | qualia | `e62d10a` | Code Mode UTF-8 на Windows: `-X utf8` + `reconfigure(encoding="utf-8")` в `code_worker.py` (кириллица/И, `send_message`, `team_message`; группа B) |
| B7 | 2026-12-12 | qualia | `e62d10a` | `timeout_sec` в `execute_code`: передача `cts.Token` в `innerCtx` + защита `StandardInput` от `IOException` (группа B) |
| B10 | 2026-12-12 | qualia | `e62d10a` | Потокобезопасный атомарный `EnsureWorkerScript` + 4-поточный тест параллельных `execute_code` (группа B) |
| P-10 | 2026-12-12 | qualia | `e62d10a` | 5 автотестов `CodeModeTests.cs` (кириллица `И`, `team_message`, таймауты, параллельность; группа B) |
| B8 | 2026-12-12 | surething | `bad31af` | Опциональный `timeout_seconds` (5..`waitSeconds`) в `wait_for_user_message` + `tools.json` + `WaitTimeoutTests` (группа C) |
| P-2 | 2026-12-12 | opencode + qualia | `33bb519` | Единое написание `Keyless Harness` в Desktop, Web, `README.md` и `ru.json` (группа C0) |
| B11 | 2026-12-12 | qualia | `33bb519` | Убраны предупреждения `xUnit1031` в `TeamTests.cs:67` (async `WaitAsync`) |
| P-6 | 2026-12-12 | qualia | `6556c14` | Система обновлений Keyless Harness: GitHub Releases, SHA-256 (`SHA256SUMS.txt`), тихая установка `/S` + перезапуск на Windows, UI Desktop/Web, `ru.json`, 7 тестов `UpdateTests` |
| B9 | 2026-12-12 | opencode+qualia | `50b969f`, `31ab76b`, `1f7fa18` | OAuth для всех агентов команды (`?agent=`, выбор агента в Desktop/Web карточке подтверждения) + сохранение `Joined`-агентов в `config.json` (4 `TeamOAuthTests`) |
| P-3 | 2026-12-12 | qualia | `31ab76b`, `1f7fa18` | Вставка скриншотов (`PNG`/`CF_DIB`/`CF_DIBV5`) и файлов по `Ctrl+V` в Desktop (`ClipboardImages.cs`, `MainWindow.cs`, 3 `ClipboardImageTests`) |
| P-4 | 2026-12-12 | surething+qualia | `40b603b` | Цитирование фрагментов чата в Desktop/Web (`Quote` / `Ctrl+Shift+Q`), история, `wait_for_user_message`, `RecentChatMessages()` (8 `QuoteTests`) |
| P-5 | 2026-12-12 | opencode+qualia | `0074965`, `31ab76b`, `1f7fa18` | Отображение контекста чата (`App.Context.cs`, `Snapshot().context`, индикатор и кнопки сжатия/очистки в Desktop и Web, `ContextTests`, `WebUiFeatureTests`) |
| P-9 | 2026-12-12 | opencode+qualia | `0074965`, `31ab76b`, `1f7fa18` | Управление командой в Web UI (`App.TeamApi.cs`, `/api/team/*`, `#team` с read-only для LAN, `TeamApiTests`, `WebUiFeatureTests`) |
| P-13 | 2026-12-13 | opencode | `b7809a6` | Свой прокси (`http`/`https`/`socks5`) в настройках Desktop/Web: web-инструменты, проверка обновлений, загрузки, `ngrok`/`cloudflared`/`tailscale` (`App.Proxy.cs`, `ProxyTests`) |
| B12 | 2026-12-13 | claude-opus | `758cc73` | Сообщения из оборванного платформой `wait_for_user_message` не теряются: если агент снова слушает, не сделав ни одного другого вызова, они выдаются повторно один раз (`Unanswered.Seen`/`Redelivered`, 2 `WaitTimeoutTests`) |
| P-1 | 2026-12-13 | claude-opus | `bad31af`, `a9daf6f` | MCP-промпт `/listen` (единственный, запускает цикл; гайд как user-сообщение по-прежнему не отдаётся), подсказки панели подключения, `timeout_seconds` в `## Listening` |
| ID-2 | 2026-12-13 | opencode | `0d8355b` | `delete_path` с `trash: true` удаляет в корзину Windows (`SHFileOperationW`, без модальных окон), по умолчанию как раньше; размер файла читается до удаления (6 `TrashTests`) |
| ID-4 | 2026-12-13 | opencode | `458f348` | �нструмент `system_stats`: CPU, RAM, диски, аптайм, батарея, ОС (`App.SystemStats.cs`, `SystemStatsTests`) |
| P-17 | 2026-12-13 | opencode | `63a2f09` | Собственные тонкие скроллбары в Desktop (`UiKit.cs`) и Web (`ui.html`) без перекрытия контента (3 `ScrollbarTests`) |
| Ревью 0.5.0 #1-#5 | 2026-12-13 | opencode | `de42b16` | Прокси: логин уходит в `WebProxy.Credentials` (раньше 407), агенты видят `scheme://***@host:port`, удалённым и LAN-видам прокси не отдаётся, адрес без порта отклоняется, туннели получают переменные прокси и перезапускаются один раз (`ProxyTests`) |
| Ревью 0.5.0 #6-#9 | 2026-12-13 | claude-opus | `da658d9` | Повторная выдача после оборванного `wait_for_user_message`: гайд, команда и `system_info` не считаются действием, `execute_code` считается только по вызовам внутри него, перенос prompts, em dash в предупреждении (3 `WaitTimeoutTests`) |
| Ревью 0.5.0 #10-#18 | 2026-12-13 | gemini-neon | `256c187` | Корзина: `IFileOperation` с sink, отменяющим окончательное удаление, проверка пути до вопроса, сброс снимка при ошибке; `system_stats`: тип диска до `IsReady`, Stop, ограничение процентов, страница macOS из `vm_stat`, read-only в Code Mode (`TrashTests`, `SystemStatsTests`) |
| B17 | 2026-12-13 | claude-sonnet | `2978226` | `Reparent.Free` перед повторной вставкой строк команды и Skills в Desktop: больше нет `already has a visual parent` (7 `PanelsRenderTests`) |
| B20 | 2026-12-13 | claude-sonnet | `16a9db6` | Desktop: переключение пресета темы сбрасывает старый `/* @palette */`, сохраняя пользовательские правила (`ThemeCss.cs`, 7 `ThemePaletteTests`) |
| B22 | 2026-12-13 | gemini-neon | `6a642f6` | Desktop UI-thread load: троттлинг `CommandCard` (60 мс) и `ScrollToEnd` (50 мс), остановка `_blink` на скрытых вкладках и `Term.Poll` при закрытии окна (10 `DesktopUiLoadTests`) |
| P-19 | 2026-12-13 | opencode | `c45718e` | Стилизация `ComboBox` (Desktop `UiKit.cs`) и `select` (Web `ui.html`, `color-scheme`, без `<label>`-обёрток) под палитру темы (13 `ComboBoxTests`) |
| B18 | 2026-12-13 | gemini-neon | `3257aec` | Desktop layout (P1): `UiKit.FlexRow` и `DesktopLayout`, фикс наезда бейджа `CommandCard`, `TextTrimming` в заголовках, `WrapPanel`+`ScrollViewer` в `BuildWelcome`, `FitLivePane` при `MinWidth=820`, `FitSheet` при `_uiScale>1`, авто-gutter и `MinWidth`/`MaxWidth` `ComboBox` (20 `DesktopLayoutTests`) |
| B19 | 2026-12-13 | gemini-neon | `ca5d7b8` | Web UI (P1): `#team` в селекторе оверлеев, `GET /api/skills` + `#skillEdit` + `SaveSkill` сохраняют `title`/`triggers`/`files`/`mode`, `openInstructions` блокирует Save на время загрузки + Web-часть B21 (Esc/drop) (5 `WebUiFeatureTests`) |
| B21 | 2026-12-13 | claude-sonnet+gemini-neon | `7cdb2c1`, `ca5d7b8` | Модалки и drag-and-drop: Tab-ловушка, `FocusInput()`, `PanelSpec.OnBack` для Esc в Files/Skills/Projects, `DragOverEvent` (`ModalNav.cs`, 17 `ModalNavTests`); Web Esc/drop в `ca5d7b8` |
| B24 | 2026-12-13 | claude-sonnet+gemini-neon | `f417948`, `a44734b` | Локализация Desktop/Web: `RawText.Raw` (`i18n:raw`), `UiText`, `Loc.Json` пустой в EN, кеш `App.UiHtml` по `Loc.Lang`, перевод `#lanPair` |
| P-20 | 2026-12-13 | opencode-gpt-luna+gemini-neon | `4cab866` | Тумблеры 36×20 вместо чекбоксов (`UiKit.SwitchTemplate` с `Grid(Auto,*)` в Desktop, `ui.html` CSS в Web, `ToggleTests`) |
| B23 | 2026-12-13 | gemini-neon | `a44734b` | Стилизация `MenuFlyoutPresenter`/`ContextMenu`/`MenuItem`, `:pressed`/`:disabled` кнопок, `CaretBrush`/`SelectionBrush`, `GridSplitter`; в Web `color-scheme` и починка `--term`/`--bad`/`<h5>` в блоке обновлений (`ThemeStyleTests`) |
| P-15 | 2026-12-13 | claude-sonnet+gemini-neon | `92e3ccf`, `35b7c6a` | Прокрутка СКМ (зажатием pan и кликом автоскролл) в Desktop (`MiddleScroll.cs`, 51 тест) и Web (`ui.html`) |
| P-16 | 2026-12-13 | claude-sonnet+gemini-neon | `35b7c6a`, `427970d` | Контрольные точки (якоря/навигация по сообщениям пользователя): Web `#cpNav`/`#cpPop` + `Alt+Up`/`Alt+Down` (`35b7c6a`), Desktop `Desktop/Checkpoints.cs` + `Feed.UserCheckpoint` + `MainWindow.cs` + `CheckpointsTests.cs` (`427970d`, 489/489, 0 предупреждений) |
| P-21 | 2026-12-13 | gemini-neon | `3927770`, `8292b16`, `661b837` | Распределение нескольких моделей по одному MCP-ключу агента: `App.ModelGroups.cs` (`/mcp/<key>/<model>`, `?model=`, `X-Keyless-Model`, `set_model`, `@agent:model`, `/api/models/*`, `ModelGroupsTests`), Web `#team` (`8292b16`) и Desktop `Panels.Connect` (`661b837`) |
| P-14 | 2026-12-13 | gemini-neon | `d589341`, `35b7c6a`, `661b837`, HEAD | Постоянные API-и локальные агенты: `App.Hosted.cs` (OpenAI/Anthropic, DPAPI `Secrets`, `/api/hosted/*`, `HostedAgentTests`, `SecretsTests`), Web `#hosted` + `#hostedPills` (`35b7c6a`), Desktop `HostedPanelHelpers` + `Panels.HostedAgents` (`661b837`) + сайдбар и `_hostedPills` в `MainWindow.cs` (`HostedUiTests`, `DesktopParityTests`) |
| P-18 | 2026-12-13 | gemini-neon | `3a0e915`, HEAD | Паритет Web и Desktop UI: фикс B20 в Web (`stripPaletteBlock`), выбор языка EN/RU в Settings обоих UI + `config.json`, `Ctrl+F`/`Ctrl+,` в Web, `Ic.Down`, проверка идентичности 7 пресетов тем (`DesktopParityTests`, 494/494, 0 предупреждений) |

## Журнал передачи

- 2026-12-12 (`qualia`): Группа A (`B1`–`B5`) влита в `main` коммитом `dc3a1ab` (`dotnet test`: 87/87). Стартовали параллельно: **B** (`qualia`), **C** (`surething`), **C0** (`opencode`).
- 2026-12-12 (`qualia` + `surething` + `opencode`): влиты группы **B** (`e62d10a`), **C** (`bad31af`: `B8` + серверная часть `P-1`) и **C0** + `B11` (`33bb519`). Полный `dotnet test`: 100/100, 0 предупреждений.
- 2026-12-13 (`claude-opus` + `opencode`): влиты `P-13` (`b7809a6`), `B12` (`758cc73`), `P-1` (`a9daf6f`), `ID-2` (`0d8355b`), `ID-4` (`458f348`). Полный `dotnet test`: 174/174, 0 предупреждений. Релиз `0.5.0`.
- 2026-12-13 (`claude-opus` + `opencode` + `gemini-neon` + `claude-sonnet`): по ревью 0.5.0 (`gemini-neon`, 18 замечаний) влиты `256c187`, `de42b16`, `da658d9`, затем `B17` (`2978226`). Полный `dotnet test`: 210/210, 0 предупреждений. Релиз `0.5.1`.
- 2026-12-13 (`gemini-neon` лид + `claude-sonnet` + `opencode`): влиты `B20` (`16a9db6`), `B22` (`6a642f6`), `P-19` (`c45718e`), полный `dotnet test`: 261/261, 0 предупреждений. Далее: `opencode` -> `P-20` + `B19`, `gemini-neon` -> `B18` + `P-14` (`App.Hosted.cs`).
- 2026-12-13 (`gemini-neon` лид + `claude-sonnet` + `claude-opus`): влиты `B24` (`f417948`, `a44734b`), `P-14` backend (`d589341`) и Web UI (`35b7c6a`), `P-20` (`4cab866`), `P-15` Desktop+Web (`92e3ccf`, `35b7c6a`), `B23` (`a44734b`), `P-16` Web (`35b7c6a`). В работе: `P-14` Desktop UI (`claude-opus`), `P-16` Desktop (`gemini-neon`).
- 2026-12-13 (`gemini-neon` лид + `claude-sonnet`): полностью закрыты группы **I** (`P-14`, `P-21`) и **J** (`P-15`–`P-20`, `B17`–`B24`). Полный `dotnet test`: 494/494, 0 предупреждений. Открытых багов 0. Остались планы: `P-8` (темы), `P-7` (macOS), `P-11` (декомпозиция UI), `P-12` (финальная синхронизация доков/graphify).

### v0.6.0 (Группы K, L, F — все влиты в `main`, 542/542 тестов, 0 предупреждений)
- **P-25** (`0e51784`, `3cecef5`): SSE-стриминг Hosted Agents (OpenAI + Ollama/LM Studio `tok/s`, Anthropic thinking `signature`), TTFT/tok/s и живые фазы в Desktop и Web UI.
- **P-26** (`ef2d41c`, `77016d3`): разделение `stdout`/`stderr`, живой поток `job_output`/`job_end` в Desktop (`LivePane`) и Web (`ui.html`), MCP Streamable HTTP SSE `notifications/progress` по `_meta.progressToken`.
- **P-27** (`3d7ba13`): честная оценка токенов (ASCII/кириллица) + разбивка `prompt/tools/messages/memory` + смысловая LLM-компактификация контекста Hosted Agents с фолбеком.
- **P-28** (`6f48ba5`, `41eb60a`): бесшовный Handoff при переподключении MCP-клиента (`App.Handoff.cs`, работа `claude-opus`), адаптивный интервал `wait_for_user_message` и UI-баннер «уснувшего» агента с кнопкой пробуждения.
- **P-22** (`62beb3b`, `77016d3`): интерактивные карточки-опросники `ask_user` (single/multi-select, «Другое», пакеты вопросов) в Desktop и Web UI + `/api/question/*`.
- **P-23** (`ab14e2a`): звуки уведомлений (in-memory PCM WAV через `winmm` на Desktop + Web Audio API в Web, тумблер `soundNotifications`).
- **P-24** (`559d01b`): прозрачная квадратная иконка без тёмного фона (`assets/keyless.png` + `assets/keyless.ico`, 0 пикселей каёмки).
- **P-39** (`b39b88f`): встроенный `web_search` через прокси `P-13` (DuckDuckGo HTML/Lite без ключа + опциональные Tavily/Brave/Serper/SearXNG).
- **P-40** & **P-41** (`41eb60a`): MCP Context I/O Ledger (экономия Code Mode, топ тяжёлых вызовов), `Model Think Time` vs `Tool Time`, `rate10s`/`rate60s`/`inFlight`, `Cache Hit %`, разбивка `cached/uncached/output`, стоимость сессии + HUD и Turn Inspector в Desktop и Web.
- **P-42**: скриншот конкретного окна (`win_screenshot window=`), пофрагментный бинарный I/O (`read_file_base64`/`write_file_base64`) и архивы (`make_zip`/`extract_zip` с защитой от Zip-Slip и Zip-Bomb).
- **P-8 (бэкенд)** (`40c5e2a`): `App.Themes.cs`, `/api/themes/*`, MCP `list_themes`/`manage_theme` (UI-студия в `v0.7.0` после `P-11`).
- **B25** (работа `claude-opus`): `code_worker.py` пишет `json.dumps(..., ensure_ascii=True)` в обеих записях на stdout-пайп + 2 `CodeWorkerEncodingTests` (защита от `UnicodeEncodeError` на cp1251 независимо от флагов Python).

### v0.6.2 (Группа S — влито в `main` на `9b88dd4`, 671/671 тестов, 0 предупреждений)
- **B25** (`Desktop/UiKit.cs`, `Desktop/Panels.cs`): тумблеры `SwitchThumb` анимируются и выровнены по правому краю строки как в Web.
- **B26 & P-48** (`Desktop/MainWindow.cs`, `Panels.cs`, `UiKit.cs`, `Web/ui.html`): паритет Desktop ↔ Web UI (карточка `#main`, сайдбар 248px, топбар 46px, `#ctxPill`, Team, `Project | All`, новый чат, Ctrl+L, подвал композитора), сборка `0.6.2` (`dist/keyless.exe` + `dist/keyless-setup.exe`).
- **B26-i** (`952082c`, `Desktop/Feed.cs`): плавающая кнопка `Quote` при выделении текста в ленте Desktop (`DesktopLiveFeedQuoteTests`).
- **B27** (`Desktop/MiddleScroll.cs`, `MainWindow.cs`): браузерный автоскролл по СКМ (`якорь` + отклонение курсора, мёртвая зона 12 px).
- **B28** (`Web/ui.html`): восстановлены стили полей и рамок в модалке `#hosted`.
- **B29** (`952082c`, `9b88dd4`, `App.Chats.cs`, `App.Events.cs`, `App.Tools.cs`, `App.Hosted.cs`): изоляция чатов (`SwitchChat` только меняет UI-просмотр, `AgentContext`/память/approvals/`HostedRuntime` привязаны к чату агента; `ChatRoutingTests`, `HostedAgentTests`).
- **P-pv**: встроенное превью HTML через WebView2 (`PreviewPane` + `WebView2Host`) с фолбеком на Edge.
- **P-46**: автосмена ведущего (`Lead`) при уходе первого агента в offline и возврат при подключении.
- **P-49 & P-50**: доработка мульти-модельного роутинга по одному MCP-ключу и поддержка переключения моделей в одном API-агенте.
- **P-51**: кнопка прокрутки в самый низ чата при прокрутке вверх (Desktop и Web UI).
- **P-52** (`395b0bc`): контрольные точки сообщений пользователя смещены влево столбиком (`DesktopLiveCheckpointColumnTests`, `CheckpointsTests`).

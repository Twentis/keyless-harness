# keyless и PC Bridge: сравнение инструментов

Два MCP-сервера на одном ПК, но с разными задачами.

| | **keyless (v0.4.0)** | **PC Bridge** |
|---|---|---|
| Что это | харнесс: MCP + чат с человеком + проекты/инструкции + окно + веб-UI + туннели | сервер доступа к ПК: файлы, консоль, экран, мышь |
| Инструменты в обычном режиме | 59 в схеме `tools.json`, на Windows в режиме `off` доступно 44 (+2 в Code Mode = 46) | 45 доступных PC Bridge инструментов |
| Инструменты в Code Mode | три режима: `off` (обычный), `hybrid` (4 чат-инструмента + `search_tools` и `execute_code`) и `strict` (только `search_tools` и `execute_code`); изолированный Python AST-воркер (`keyless.<tool>(...)`) | наружу выставлены 2: `search_tools` и `execute_code`; внутри доступны инструменты PC Bridge |
| Проекты и инструкции | «No Project» (`~/.keyless/workspace` по умолчанию), горячее переключение проектов, `KEYLESS.md` / `CLAUDE.md` / `.keyless/rules` / `.keyless/workflows` | один глобальный контекст сервера |
| Кто подключается | любой MCP-клиент; OAuth-подтверждение или Bearer токен/ссылка | любой MCP-клиент; статический bearer token и OAuth 2.1 |
| OAuth для MCP-клиентов | есть: браузерный вход, пользователь подтверждает запрос в keyless; ключ вручную вводить не нужно | есть: регистрация клиента, Authorization Code + PKCE, refresh и отзыв токенов |
| Оболочка команд | `cmd` на Windows, `sh`/`bash` на macOS/Linux | PowerShell |
| Разрешения | подтверждение команд/записи, `--auto`, guard, авто-откат файлов (`undo_change`) | подтверждение опасных команд, диалог; Code Mode сохраняет серверные проверки |

Оба умеют: читать/писать/править файлы, отслеживать и откатывать изменения (`list_changes`, `undo_change`), смотреть изображения (`view_image`), проверять `git status` (`get_git_status`), искать, запускать команды и фоновые задачи, качать файлы, ходить в сеть, снимать скриншот, работать с буфером обмена и процессами, а также предоставлять **Code Mode**.

## OAuth и Code Mode в PC Bridge и keyless

**OAuth 2.1** — способ аутентификации удалённого MCP-клиента без ручного ввода токена. Сервер выступает OAuth authorization server (RFC 7591, Authorization Code + PKCE S256). В keyless пользователь подтверждает запрос прямо в окне или веб-интерфейсе; Bearer-вариант также остаётся доступен.

**Code Mode** меняет форму MCP API. Вместо регистрации всех инструментов по отдельности MCP-клиенту показываются `search_tools` и `execute_code`:

- в **keyless** поддерживаются три режима (`--code-mode` или настройки/проект): `off`, `hybrid` (сохраняет `wait_for_user_message`, `send_message`, `ask_user`, `get_instructions` плюс `search_tools` и `execute_code`) и `strict` (только `search_tools` и `execute_code`). Скрипт исполняется через `code_worker.py` (Python) с AST-проверкой без опасных импортов, а вызовы `keyless.<tool>(...)` проходят те же серверные проверки, подтверждения и журнал изменений;
- в **PC Bridge** аналогично выставляются 2 инструмента поверх `pcbridge.<tool>(...)` через локальный Python worker.

## Инструменты и возможности, которые есть только у keyless

| Инструмент / функция | Зачем |
|---|---|
| `wait_for_user_message`, `send_message` | двусторонний чат с человеком: агент ждёт сообщение и отвечает |
| `ask_user` | вопрос с кнопками-вариантами и ожидание ответа |
| `log_thought` | план и заметки в окне (видно человеку) |
| `memory_read/_add/_forget` | долговременная память между сессиями |
| `team_status/_message/_board`, `claim_files` | несколько агентов в одном чате: роли, доска задач, захват файлов |
| `use_skill` | 12 встроенных + пользовательские навыки и `/workflow`-сценарии |
| `share_file`, `show_html` | отдать файл в чат карточкой, открыть HTML в боковой панели |
| `log_search` | показать в окне поиск, сделанный платформой агента |
| `get_instructions`, `set_model` | глобальные/проектные инструкции (`KEYLESS.md` / `CLAUDE.md` / правила) |
| `agent_desktop` (Windows) | управление окнами через дерево доступности OS (UIA `@refs`, без скриншотов) |
| `find_files`, `search_files`, `multi_edit` | поиск по имени/regex и несколько правок файла одной транзакцией |
| Проекты, UI-темы, туннели, LAN-пары | «No Project» по умолчанию, живой фильтр чатов, палитра/CSS/масштаб, ngrok/Cloudflare/Tailscale |

## Инструменты, которые есть только у PC Bridge

| Инструмент | Зачем |
|---|---|
| `mouse_click`, `mouse_drag`, `scroll`, `type_text`, `press_keys` | низкоуровневое управление мышью и клавиатурой по координатам |
| `read_screen_text`, `click_text` | OCR экрана и клик по видимому тексту |
| `list_windows` | список окон (в keyless на Windows аналогично работает `agent_desktop` `list-windows`) |
| `make_zip`, `extract_zip` | упаковка и распаковка архивов |
| `read_file_base64`, `write_file_base64` | пофрагментная работа с бинарными файлами |
| `blender_run_python`, `blender_render`, `blender_open_gui` | встроенные инструменты для Blender |
| `web_search` | поиск в интернете (DuckDuckGo) |
| `system_stats` | CPU, память, диски, аптайм, батарея |
| `call_antigravity` | делегирование в CLI `agy` |
| `get_system_prompt`, `server_info` | системный промпт и состояние сервера |
| `open_path` | открыть файл/папку/ссылку (в keyless есть `win_open` / `mac_open` / `linux_open`) |

## Различия в одинаковых по названию инструментах

| Возможность | keyless | PC Bridge |
|---|---|---|
| Удаление | без корзины, с подтверждением; снимок сохраняется для `undo_change` | в корзину, можно восстановить |
| Скриншот | все мониторы (`win_screenshot`) | экран или конкретное окно (`screenshot(window=)`) |
| Фоновые задачи | `job_status`, `job_kill` | `job_status`, `job_stop` |
| Чтение файла | строки с номерами; картинки через `view_image` | текст + base64 для бинарных + `view_image` |
| Сеть | `fetch_url`, `http_request`, `download_file` | `http_get`, `download_file`, `web_search` |
| Автоматизация GUI (Windows) | UI Automation без скриншотов (`agent_desktop`) | координаты мыши/клавиатуры + OCR экрана |

## Вывод

- **keyless (v0.4.0)** — это полноценный MCP-харнесс: он держит соединение, проекты/пространства, инструкции (`KEYLESS.md`/`CLAUDE.md`), чат, откат файлов, Live-панель, команду агентов, десктопную UI-автоматизацию (`agent_desktop`) и **Code Mode** (`off` / `hybrid` / `strict`).
- **PC Bridge** остаётся специализированным сервером для пиксельного управления вводом, OCR, архивов и прямой интеграции с Blender.

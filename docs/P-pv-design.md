# P-pv: превью `show_html` в Desktop — дизайн

Статус: спайк (только чтение), автор claude-opus. Цель: решение пользователя «делать до v0.7.0».

## Как это работает сейчас
- `show_html(path)` → `App.Tools.cs: PreviewUrl` кладёт папку страницы в `previews[tok]` (до 200 токенов, 12 hex) и возвращает `/p/<tok>/<file>`; событие `preview { path, name }`.
- `App.Http.cs: ServePreview` отдаёт файлы только внутри этой папки, `no-store`, `nosniff` и **`Content-Security-Policy: sandbox allow-scripts allow-forms allow-popups allow-modals allow-downloads`** — страница получает непрозрачный origin, к API keyless и к cookies UI доступа нет.
- Web: панель `#pv` справа с iframe на этот адрес.
- Desktop сейчас: в ленте карточка «Page ready» → `OpenFile(path)` (системный браузер по `file://`, без sandbox и без CSS/JS через сервер).

## Варианты для Desktop (Avalonia 11.2.3)
| Вариант | Встраивание | Зависимость | Платформы | Минусы |
|---|---|---|---|---|
| **A. WebView2 через `NativeControlHost`** | да, панель справа как в Web | `Microsoft.Web.WebView2` (NuGet, бесплатная лицензия SDK; рантайм Evergreen уже есть в Win10/11 — на этом ПК 158.0) | Windows | ~300–400 строк обвязки HWND; не рисуется в headless |
| B. Avalonia WebView (Accelerate) | да | коммерческая лицензия | Win/macOS/Linux | платно |
| C. Сторонние `WebView.Avalonia` | да | community-пакеты, поддержка 11.2 неровная | разные | риск заброшенности |
| **D. Окно приложения Edge (`msedge --app=<url>`)** | нет, отдельное окно | нет | Windows (+ любой браузер на macOS) | не встроено |

## Рекомендация
**A как основной путь, D как запасной** (нет рантайма WebView2, не Windows, ошибка инициализации). Это даёт паритет с Web без платных зависимостей; macOS (P-7) позже через WKWebView за тем же интерфейсом.

## Безопасность
- Загружаем только `http://127.0.0.1:<port>/p/<tok>/...` того же процесса. `NavigationStarting`: всё остальное отменяется; внешние http(s)-ссылки открываются в системном браузере, `file://`, `javascript:` и прочие схемы блокируются.
- `NewWindowRequested`: не открывать окно WebView, а отправлять ссылку по тому же правилу.
- Выключить: host objects (`AddHostObjectToScript` не используется), `AreDevToolsEnabled` в Release, автозаполнение и сохранение паролей. Отдельная папка профиля `~/.keyless/webview2` без общих cookies.
- CSP sandbox остаётся на сервере: страница не может обратиться к API keyless.

## План работ (по файлам)
1. `Desktop/PreviewPane.cs` (новый): панель справа (заголовок, имя файла, Обновить, Открыть в браузере, Закрыть) поверх интерфейса `IPreviewHost` (`Navigate(url)`, `Reload()`, `Dispose()`).
2. `Desktop/WebView2Host.cs` (новый, Windows): `NativeControlHost` + `CoreWebView2Environment`/`Controller`, правила навигации выше.
3. `Desktop/EdgeAppHost.cs` (новый): запасной путь — `msedge --app`, иначе системный браузер.
4. `Desktop/MainWindow.cs`: колонка превью рядом с лентой (как `_liveCol`), открытие по событию `preview` и по клику в карточке «Page ready»; ширина сохраняется.
5. `Desktop/Feed.cs`: карточка `preview` открывает панель, а не `file://`.
6. `App.Tools.cs`: метод получения URL по пути для Desktop (уже есть `PreviewUrl`) — без изменений протокола.
7. `KeylessHarness.csproj`: `Microsoft.Web.WebView2` (только Windows-сборка, условный `PackageReference`), проверить размер установщика.

## Как тестировать (сами, без пользователя)
- Headless (`Avalonia.Headless`): `PreviewPane` с фейковым `IPreviewHost` — открытие по событию, URL с токеном, белый список навигации, запасной путь при ошибке инициализации, сохранение ширины, закрытие.
- Юнит: правило навигации (`IsAllowed(url)`) таблицей случаев.
- Реальный WebView2: `[Trait("Category","Windows")]` интеграционный тест — поднять тестовый сервер, открыть окно с `WebView2Host`, дождаться `NavigationCompleted`, снять `CapturePreviewAsync` в `bin/pv-check/`; запускается на этом ПК, в CI пропускается.

## Оценка
L: 1–1.5 дня работы одного агента (MainWindow.cs и новые файлы), плюс ревью.

## Нужно решение пользователя
Добавить NuGet-пакет `Microsoft.Web.WebView2` (официальный от Microsoft, бесплатный, только для Windows-сборки).

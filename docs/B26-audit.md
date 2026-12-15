# B26: Аудит различий Desktop UI и Web UI (`P-18`)

Read-only сравнение `src/KeylessHarness/Web/ui.html` с Desktop UI (`MainWindow.cs`, `Panels.cs`, `UiKit.cs`, `LivePane.cs`, `Feed.cs`).  
Оценка трудоёмкости: **S** — до 1 ч (токен, стиль, кнопка, хоткей); **M** — 2–4 ч (секция, виджет, диалог); **L** — 1+ день (новая подсистема/компонент).  
Уже в работе на доске (отмечено в таблице, не дублировать): `#1` (`B27` автоскролл СКМ), `#3` (`B25` анимация и выравнивание тумблеров), `#4` (`B28` стили полей `#hosted` в Web).

---

## 1. Оболочка, дизайн-токены и базовые контролы

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Карточка основного окна (`#main`) | `#main` обёрнут в скруглённую панель (`border: 1px solid var(--line); border-radius: 16px; background: var(--panel)`) поверх `--bg` с внешним отступом `padding: 4px 4px 4px 0` | Плоский стык сайдбара и рабочей области на `--bg`, без внешней рамки и скругления `16px` | `Desktop/MainWindow.cs` (`L249`, `L413`) | S |
| Нижняя статус-строка vs футер композера | Нет нижней статус-строки: папка/режим подтверждений живут в `.cfoot` внутри композера (`#cfL`, `#cfR`), апдейт — в сайдбаре (`#updBadge`), контекст — в топбаре (`#ctxPill`) | Постоянная VSCode-подобная нижняя полоса (`_stChip`, папка, режим, `live`, `_stCtx`, `_stUpdate`, версия) — визуально утяжеляет окно и дублирует топбар | `Desktop/MainWindow.cs` (`L425`–`L460`) | M |
| Базовый размер и межстрочный интервал текста | `body`: `14px/1.5`, ответ агента `.agent .body`: `14.5px/1.65`, бабл пользователя: `14px` | `UiKit.T(...)` по умолчанию `13px`, поле ввода `13.5px`, `Rich` `LineHeight = fs * 1.55` (чуть мельче и плотнее, чем Web) | `Desktop/UiKit.cs` (`L165`), `Desktop/MainWindow.cs` (`L338`), `Desktop/Feed.cs` (`L435`) | S |
| Шрифтовые стеки (`Sans` / `Mono`) | `--sans: ui-sans-serif, system-ui, -apple-system, "Segoe UI", Inter, ...`; `--mono: ui-monospace, "SF Mono", "Cascadia Code", Consolas, ...` | `Sans = "fonts:Inter#Inter, Segoe UI, Arial"`; `Mono = "JetBrains Mono, Cascadia Code, ..."` (хорошо, но при отсутствии JetBrains Mono возможен визуальный сдвиг метрик) | `Desktop/UiKit.cs` (`L58`–`L59`) | S |
| Радиусы скругления контролов | `.sheet` `16px`, `.cbox` `16px`, `.user .bubble` / `pre` / `.term` / `.fresh-card` `12px`, `.nav button` / `.iconbtn` / `.send` `8px`, `.pill` `6px` | `_sheet` `14px`, `Card` / `Collapsible` `10px`, `Toast` `10px`, `send` `10px`, `_statusPill` `6px`, `agentBadge` `7px` — мелкий разнобой радиусов | `Desktop/UiKit.cs` (`L212`, `L304`), `Desktop/MainWindow.cs` (`L232`, `L350`, `L489`, `L506`) | S |
| Тумблеры (`CheckBox` → switch) | `36×20`, бегунок плавно сдвигается, выровнен по правому краю строки | Уже чинится в `#3` (`B25`): бегунок `SwitchThumb` не двигался, выравнивание справа | `Desktop/UiKit.cs` (`L352`–`L405`), `Desktop/Panels.cs` | S *(в `#3`)* |
| Автоскролл средней кнопкой (СКМ) | `#msAnchor` + плавный автоскролл от якоря | Уже синхронизируется в `#1` (`B27`) | `Desktop/MiddleScroll.cs` | M *(в `#1`)* |
| Анимации статусов и переходов | Пульсирующая точка `.st-working i` (`pulse 1.2s`), 3×3 матрица `.gs` в `#live`, плавное сворачивание сайдбара (`transition: margin .18s`) | Статичные точки/текст в статус-пилле и `_live`, мгновенное скрытие сайдбара без анимации | `Desktop/MainWindow.cs` (`L249`, `L258`, `L329`) | S |

---

## 2. Боковая панель (Sidebar)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Ширина и разделитель сайдбара | `248px`, без правой границы (разделение за счёт карточки `#main`) | `256px` + явный `BorderThickness(0, 0, 1, 0)` | `Desktop/MainWindow.cs` (`L249`) | S |
| Отдельный пункт меню **Team** | В `.nav` есть кнопка `#openTeam` («Team») — открывает отдельную модалку `#team` | В сайдбаре кнопки `Team` нет; управление командой спрятано внутри `Connect an agent` | `Desktop/MainWindow.cs` (`L185`–`L196`), `Desktop/Panels.cs` (`L141`) | S |
| Переключатель фильтра чатов (`Project \| All`) | Сегментный контрол `.seg` с обводкой, фоном `--panel` и активной плашкой | Две текстовые `link`-кнопки `Row(_chatProjBtn, _chatAllBtn)` с подсветкой цвета текста, без рамки сегмента | `Desktop/MainWindow.cs` (`L215`–`L218`, `L1231`–`L1237`) | S |
| Кнопка «New chat» | Акцентная карточка `.nav #newChat` (`--accent-bg` + `--accent-line`, `height: 32px`, `border-radius: 8px`) | `Padding(10, 7)` и стиль зависит от класса кнопки; высота и визуальный вес отличаются от 32px-строк Web | `Desktop/MainWindow.cs` (`L186`–`L188`) | S |
| Бейдж обновления в сайдбаре | Заметная кнопка `#updBadge` над блоком агента внизу сайдбара | Маленькая кнопка `_stUpdate` в нижней 26px статус-строке (легко не заметить) | `Desktop/MainWindow.cs` (`L435`) | S |
| Кнопки действий у строки чата | Иконка удаления `.x` появляется по hover (`opacity: 0 → 1`) | Кнопки `26×26` (переименовать/удалить) видны постоянно или занимают фиксированное место | `Desktop/MainWindow.cs` (`L1294`–`L1308`) | S |

---

## 3. Верхняя панель (Topbar)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Высота и нижняя граница топбара | `height: 46px`, `border-bottom: 1px solid var(--line)` (нейтральная тонкая линия) | `Height = 52`, `BorderBrush = Accent, BorderThickness = (0, 0, 0, 2)` — толстая 2px акцентная полоса под всем топбаром | `Desktop/MainWindow.cs` (`L298`) | S |
| Индикатор контекста (`#ctxPill`) в топбаре | Кликабельная пилюля `#ctxPill` (`~N tok · X%`) прямо в топбаре, открывает `#info` на секции `Context` | В топбаре нет — вынесен в нижнюю статус-строку (`_stCtx`), открывает только контекстное меню Compact/Clear без визуальной шкалы | `Desktop/MainWindow.cs` (`L292`, `L445`–`L453`) | S |
| Иконки-кнопки топбара | `.iconbtn`: `28×28`, `border-radius: 8px` | `UiKit.IconBtn`: `32×32` — чуть крупнее и шире разнесены | `Desktop/UiKit.cs` (`L205`) | S |

---

## 4. Приветственный экран (Welcome / Fresh Hero)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Композиция карточки | Компактная карточка `.fresh-card` (`border-radius: 12px`): заголовок + бейдж проекта, путь, 3 мета-тега (`Code Mode`, `Instructions`, `Workflows`), 4 кнопки (`Projects`, `Instructions`, `Settings`, `Connect an agent`) | Нумерованный онбординг из шагов + 2 кнопки (`Connect an agent`, `Projects`); нет прямых кнопок `Instructions` и `Settings` и нет мета-тега `Workflows: N` | `Desktop/MainWindow.cs` (`L1171`–`L1220`) | S |
| Первичная модалка подключения (`#welcome`) | При первом запуске без агента показывает быструю карточку `#welcome` с Server URL / Bearer / Single link / Copy prompt | Нет отдельного компактного first-run попапа (только переход в полный `Panels.Connect`) | `Desktop/MainWindow.cs`, `Desktop/Panels.cs` | S |

---

## 5. Лента чата, сообщения и Markdown (Feed)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Встроенные превью изображений в чате | Картинки-вложения/скриншоты отображаются прямо в ленте (`<img>` с превью) | `Feed.Attachment` (`L729`) всегда рисует только файловую карточку `Open` / `Show in folder` без миниатюры `Bitmap` | `Desktop/Feed.cs` (`L729`–`L743`) | M |
| Плавающая кнопка `Quote` при выделении текста | Выделение текста в ленте показывает плавающую кнопку `#quoteBtn` («Quote (Ctrl+Shift+Q)») рядом с курсором | Только через контекстное меню ПКМ (`AddQuoteMenu`) или хоткей `Ctrl+Shift+Q` — менее очевидно | `Desktop/Feed.cs` (`L165`–`L192`), `Desktop/MainWindow.cs` (`L1938`) | M |
| Кнопка копирования ответа агента и блоков кода | Футер ответа `.agent .foot` с кнопками Copy/Quote; на каждом code-блоке кнопка Copy с иконкой | `Feed.CodeHead` и `Feed.Agent` есть, но визуальный стиль футера и inline-code (`Background = Surface2` без рамки/padding, т.к. `Run` не поддерживает `Border`/`CornerRadius`) проще, чем CSS `code` (`border: 1px solid var(--line); border-radius: 6px; padding: 1px 5px`) | `Desktop/Feed.cs` (`L349`–`L369`, `L441`, `L523`) | S |
| Индикатор работы агента (`#live`) | Анимированная 3×3 сетка `.gs` + текст фазы + живой секундомер `0.000 s` | Статичная строка в `_live` без 3×3 анимации и миллисекундного таймера | `Desktop/MainWindow.cs` (`L324`–`L332`) | S |
| Очистка видимой ленты (`Ctrl+L`) | `Ctrl+L` вызывает `clearView()` (очищает DOM-ленту чата, не сбрасывая историю на сервере) | Хоткей `Ctrl+L` отсутствует | `Desktop/MainWindow.cs` (`L1933`–`L1946`) | S |

---

## 6. Композер, вложения и действия (Composer)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Подвал композера (`.cfoot`) | Внутри `.cbox` снизу 2 кликабельные кнопки: активный проект/папка (`#cfL`) и режим подтверждений (`#cfR`) | Вынесены в общую нижнюю статус-строку окна (`folderBtn`, `modeBtn`), сам `.cbox` без `.cfoot` | `Desktop/MainWindow.cs` (`L367`–`L402`, `L428`) | S |
| Кнопка отправки (`#send`) | Квадратная `30×30`, `border-radius: 8px`, прижата `right: 5px; bottom: 5px` | `34×34`, `CornerRadius(10)`, в правой колонке `Row(_queue, send)` | `Desktop/MainWindow.cs` (`L350`, `L367`) | S |
| Меню `+` (`#plusMenu`) | Открывается из кнопки `+` слева в композере (9 действий: Memory, Instructions, Copy prompt, Status, Background jobs, Export MD, Clear context, Compact context, End session) | Схожий набор лежит в кнопке `more` в **топбаре** (а не в `+` в композере) — разная точка входа | `Desktop/MainWindow.cs` (`L292`, `L1870`–`L1889`) | S |

---

## 7. Live-панель и встроенный HTML-предпросмотр (`show_html`)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Боковая панель предпросмотра HTML (`show_html` / `#pv`) | Полноценная ресайз-панель `<aside id="pv">` с `<iframe>` (sandbox), Reload, Open in new tab, Close и перетаскиванием ширины (`#pvDrag`) | **Отсутствует**: в Desktop нет встроенного WebView/HTML-превью для инструмента `show_html` (только системный браузер при явном открытии) | `Desktop/MainWindow.cs`, `Desktop/LivePane.cs` | L |
| Live-панель активности | В Web нет многовкладочной LivePane (терминал/код/веб/план/команда) — всё в ленте и модалке `#info` | **Сильная сторона Desktop**: встроенная 5-вкладочная `LivePane` (`Terminal`, `Code`, `Web`, `Plan`, `Team`) + открепляемое окно `LiveWindow` (`Live.cs`) | `Desktop/LivePane.cs`, `Desktop/Live.cs` | — *(преимущество Desktop)* |

---

## 8. Модалка «Агент / Информация» (`#info` vs `Panels.Agent` / `Panels.Telemetry`)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Единая прокручиваемая карточка vs раздельные экраны | `#info` объединяет в одном скролле: Thoughts, Jobs, Recent file changes, Telemetry & Turn Inspector, Context (с прогресс-баром `#ctxBar`, разбивкой и кнопками Compact/Clear), Session, Phone/LAN, Connect, OAuth clients | Разбито на 3 разных модальных окна: `Panels.Agent` (вкладки Thoughts / Jobs / Changes / Session / Log), `Panels.Telemetry` (из HUD-пилюли) и `Panels.Connect` | `Desktop/Panels.cs` (`L1087`, `L1449`) | M |
| Визуальная секция `Context` (`#ctxBar` + разбивка + кнопки) | Прогресс-бар заполнения окна контекста (`#ctxBar`), таблица разбивки токенов (`#ctxKv`) и кнопки `Compact context` / `Clear context` | В `Panels.Agent` вкладки/секции `Context` с прогресс-баром нет; разбивка видна только в tooltip статус-строки `_stCtx`, действия — в ПКМ-меню | `Desktop/Panels.cs` (`L1449`–`L1575`), `Desktop/MainWindow.cs` (`L445`–`L453`) | M |
| Список и отзыв OAuth-клиентов (`#oauthClientList`) | Секция **OAuth clients** со списком подключённых клиентов и кнопкой `Revoke` (`/api/oauth/revoke-client`) | **Отсутствует полностью** (ни в `Panels.Connect`, ни в `Panels.Agent`) | `Desktop/Panels.cs` (`L84`–`L445`, `L1449`) | M |

---

## 9. Подключение и Команда (`#team` / `#connSec` vs `Panels.Connect`)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Отдельная модалка Team vs объединённый `Connect` | `#team` — самостоятельная модалка из сайдбара с быстрой кнопкой `API agents` в шапке | Команда встроена внутрь `Panels.Connect` ниже ссылок подключения (при большом числе агентов и маршрутов моделей модалка становится очень длинной) | `Desktop/Panels.cs` (`L141`–`L425`) | M |
| Кнопка показа/скрытия Bearer-токена | Компактная иконка-глаз `.iconbtn#showTok` рядом с полем токена | Текстовая кнопка `Btn("Show", ...)` | `Desktop/Panels.cs` (`L94`) | S |

---

## 10. API / Hosted-агенты (`#hosted` vs `Panels.HostedAgents`)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Выбор модели из загруженного списка | `<input id="hModel" list="hModels">` с нативным `<datalist>` (свободный ввод + выпадающий список загруженных моделей) | Проверяется через `ComboBox`/текстовое поле в `Panels.HostedAgents`; стили полей в Web сейчас выравниваются в `#4` (`B28`) | `Desktop/Panels.cs` (`L446`–`L735`) | S *(Web в `#4`)* |
| Двухколоночная сетка формы (`.hgrid`) | Компактные пары полей (`Name \| Role`, `Provider \| Base URL`, `Effort \| Context window`, `Max output \| Max steps`) | Вертикальный стек полей (`StackPanel`), форма заметно длиннее по вертикали | `Desktop/Panels.cs` (`L446`–`L735`) | S |

---

## 11. Настройки (`#settings` vs `Panels.Settings`)

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Палитра из 6 цветов (`Custom palette`) | Нативные `<input type="color">` (системный визуальный color picker) + превью HEX-кода в 2-колоночной сетке `.pal-grid` | Текстовые поля HEX + цветной квадратик без визуального диалога выбора цвета | `Desktop/Panels.cs` (`L940`) | M |
| Кнопка `Reset CSS` (`#s_css_rst`) | Под полем `Custom CSS (~/.keyless/theme.css)` есть кнопка `Reset CSS` в 1 клик | Кнопки `Reset CSS` нет — нужно вручную стирать текст и сохранять | `Desktop/Panels.cs` (`L943`) | S |
| Индикатор системного акцента Windows (`#s_sys_dot`) | Рядом с тумблером «Use Windows system accent» показан цветной кружок текущего системного акцента | Цветного индикатора-точки нет | `Desktop/Panels.cs` (`L939`) | S |
| Контрол масштаба интерфейса (`Interface scale`) | Интерактивный степпер `− / 100% / + / 100%` (мгновенный шаг ±10%) | `ComboBox` с фиксированным списком значений | `Desktop/Panels.cs` (`L942`) | S |
| Порядок секций | Confirmations → Agent → Other devices → Connection → Interface → Updates | Connection → Confirmations → Agent → Interface → Other devices → Updates (разный порядок при переключении между Web и Desktop) | `Desktop/Panels.cs` (`L911`–`L1035`) | S |

---

## 12. Проекты, Инструкции, Скиллы, Файлы, Память

| Что | Web (`Web/ui.html`) | Desktop | Файл | Оценка |
|---|---|---|---|---|
| Редактор инструкций (`#instructions` vs `Panels.Instructions`) | Двухколоночная сетка `.ins-grid` (Global слева, Project справа) — удобно сравнивать и править бок о бок | Вертикальное расположение полей (Global над Project) | `Desktop/Panels.cs` (`L1727`–`L1795`) | S |
| Скиллы / Проекты / Файлы / Память | Полный паритет полей (в т.ч. triggers/files/mode в Skills, overrides в Projects, breadcrumb + image preview в Files) | Функциональный паритет достигнут; в Desktop дополнительно есть нативный диалог `Browse…` для выбора папок | `Desktop/Panels.cs` (`L1187`, `L1279`, `L1403`, `L1585`) | — |

---

## Итог и рекомендуемый порядок закрытия (для `v0.7.0` / `P-18`)

1. **Функциональные пробелы Desktop (высокий приоритет):**
   - **OAuth clients list & revoke** в `Panels.Connect` / `Panels.Agent` (**M**) — единственная security-функция Web, которой нет в Desktop.
   - **Вкладка/секция `Context` с прогресс-баром** в `Panels.Agent` + кликабельный `#ctxPill` в топбаре (**M**).
   - **Превью изображений в `Feed.Attachment`** (**M**) — скриншоты и присланные агентом картинки сейчас видны только как файл для скачивания.
   - **Встроенное HTML-превью `show_html`** (**L**) — требует WebView2/аналог или отдельного решения, лучше вынести в отдельную задачу.
2. **Быстрые визуальные и UX-победы (пакет S-правок):**
   - Убрать 2px акцентную полосу под топбаром (`BorderThickness = 1, BorderBrush = Edge`, высота `46–48px`), скруглить основную карточку `#main` (`14–16px`), унифицировать радиусы (`Card` 12px, `sheet` 16px) и базовый шрифт (`13.5–14px`).
   - Добавить кнопку `Team` в сайдбар, сегментную рамку `Project | All`, кнопку `Reset CSS` и точку `#s_sys_dot` в `Settings`, степпер масштаба, хоткей `Ctrl+L` и кнопки `Instructions`/`Settings` на Welcome-экране.
   - Пульсация точки в статус-пилле и 3×3 индикатор + таймер в `_live`.


---

## Осталось после полного цикла `B26-a…l`

Повторный прогон `bin/b26-compare/run-compare.ps1` (5 пар `1280×860`, `bin/b26-compare/index.html`) после закрытия `B26-a` (`MainWindow.cs`), `B26-b` (`UiKit.cs`/`Feed.cs`), `B26-c` (`Panels.cs`), `B26-d` (превью картинок + `SHARE_DIR`), `B26-e` (`Panels.Team` + отзыв OAuth), `B26-g` (6-цветная палитра с пикером), `B26-h` (бабл пользователя справа + ответ агента без полосы), `B26-i` (плавающая кнопка `Quote`), `B26-j` (2-колоночная форма `HostedAgents`), `B26-k` (первичная модалка `Welcome`) и `B26-l` (единая прокручиваемая карточка `Agent` с якорями и `Context`).

Все пункты **S** и **M** из аудита закрыты и подтверждены живыми `Avalonia.Headless` тестами. Из видимых отличий остались только 3 осознанных архитектурных решения, ожидающих слова владельца:

| Экран | Что отличается на парах `Web` vs `Desktop` | Файл | Оценка / Статус |
|---|---|---|---|
| **Нижняя статус-строка и `.cfoot`** (`empty-chat`, `feed-code`) | Desktop сохраняет нижнюю 24px статус-строку (`_stChip`, папка, режим, `_stCtx`, `_stUpdate`, `live`, версия); в Web папка/подтверждения живут в `.cfoot` внутри композера, а статус-строки нет | `Desktop/MainWindow.cs` | **M** — ждёт решения владельца |
| **Правая `LivePane` по умолчанию** (`empty-chat`, `feed-code`) | На `1280×860` правая 5-вкладочная `LivePane` открыта по умолчанию (занимает ~460px справа); в Web аналогичной панели нет | `Desktop/MainWindow.cs`, `Desktop/LivePane.cs` | — преимущество Desktop; ждёт решения владельца |
| **Встроенный HTML-предпросмотр `show_html` (`#pv`)** | В Web есть ресайз-панель с `<iframe>` (sandbox), Reload, Open in new tab; в Desktop нет встроенного WebView (открывается в системном браузере) | `Desktop/MainWindow.cs`, `Desktop/LivePane.cs` | **L** — отдельная задача, ждёт решения владельца |

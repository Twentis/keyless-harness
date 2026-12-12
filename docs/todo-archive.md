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

## Журнал передачи

- 2026-12-12 (`qualia`): Группа A (`B1`–`B5`) влита в `main` коммитом `dc3a1ab` (`dotnet test`: 87/87). Стартовали параллельно: **B** (`qualia`), **C** (`surething`), **C0** (`opencode`).

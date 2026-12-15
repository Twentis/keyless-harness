# Аудит P-49/P-50: несколько моделей на один MCP-ключ

Источник правды: код на `main` (коммиты до `cd8a8e6`), только чтение. Ничего не чинил.

## 1. P-49 — как сейчас работает P-21 (несколько моделей под одним MCP-ключом)

### 1.1 Где хранится
- `App.ModelGroups.cs` (весь файл, 363 строк) — ядро: `LoadModelGroups`, `SaveModelGroupsConfig`, `ConfigureModelGroup`, `SelectActiveModel`, `RemoveModelSlot`, `ResolveModelSlot`, `HandleMcpSetModel`, `ModelGroupsSnapshot`.
- `App.Team.cs` — `AgentSlot.ParentAgent`, `AgentSlot.ModelTag`, `AgentSlot.MultiModel`, `AgentSlot.ActiveModel`, `AgentSlot.SessionModelMap` (строки 18–21, 429).
- Конфиг: `config.json` → `modelGroups` (массив объектов `{agent, multiModel, activeModel, models: [...]}`). Читается `LoadModelGroups()` при старте (`App.cs:356`), пишется `SaveModelGroupsConfig()`.
- API: `GET/POST/DELETE /api/models/*` в `App.Http.cs` (`HandleModelsApi`, `App.ModelGroups.cs:313–361`). Доступно только с локального хоста (LAN → 403, строка 315–319).

### 1.2 Как выбирается модель
Способы (в порядке приоритета, `App.ModelGroups.cs:75–100`):
1. Путь: `/mcp/<key>/<model>` или `/mcp/<model>` с `Authorization: Bearer <key>`.
2. Query: `?model=<model>`.
3. Заголовок: `X-Keyless-Model` / `X-Model`.
4. MCP tool `set_model(model="<model>")` — привязывает текущий `Mcp-Session-Id` к тегу модели (`SessionModelMap`).

Если модель не указана и сессия не привязана — используется родительский слот (`parent`, строка 90). Если модель указана, но не найдена и `MultiModel` включён — создаётся новый под-слот `EnsureModelSlot` (строка 98). Если `MultiModel` выключен — ошибка (строка 95–96).

`ResolveGroupTarget` (`App.ModelGroups.cs:129–146`): сообщения, адресованные родительскому агенту, пробрасываются в его активную модель-под-слот, если он онлайн; иначе — родителю.

### 1.3 Как маршрутизируется
- Каждый под-слот (`AgentSlot` с `ParentAgent != null`) — отдельная очередь (`Inbox`), отдельный `Waiter`, отдельная сессия (`McpSessions`), свой рейтинг (`CallTimes`, `RateNoted`). Ключ `Key` у под-слота `null` — gemeinsamen с родителем (`App.ModelGroups.cs:57`, `App.Team.cs:23`).
- `AgentByKey` всегда резолвит родителя первым; под-слоты доступны только через явный тег модели.
- URL под-слота: `{mcpBase}/{parent.Key}/{modelTag}` (`ModelGroupsSnapshot`, строка 210).
- `set_model` привязывает `Mcp-Session-Id` → `modelTag`, последующие вызовы сессии идут в тот под-слот.

### 1.4 Что видно в Desktop и Web
**Desktop** (`Panels.cs:453–516`, `HostedPanelHelpers.cs:160–164`):
- В карточке агента Team-экрана (только для не-hosted агентов с ключом): чекбокс "Multi-model MCP key", список моделей со статусом (online/offline), кнопки "Copy link" / "Set active" / "Remove" (danger), поле "+ Add model" когда `multiOn`.
- `TopLevelAgents` фильтрует под-слоты — они не отображаются как отдельные агенты, а только внутри блока родителя.

**Web** (`Web/ui.html:444, 1573–1648`):
- `teamModelGroup(a, grp, writable)` — рендерит блок моделей внутри родителя: чекбокс, список моделей, "Set active", "Add model".
- Под-слоты не попадают в топ-уровневый список агентов (`grp.models` рендерятся внутри `teamModelGroup`).

### 1.5 Неудобства и баги (визуально, по коду)
1. **Нет списка доступных моделей провайдера** — пользователь вводит тег модели вручную (`Input "Add model route"`), нет автодополнения или выбора из каталога провайдера (OpenAI/Anthropic/Ollama/LM Studio).
2. **Нет переключения модели в UI чата** — активная модель выбирается только в Team-панели через "Set active"; в ленте чата нет индикатора какой модели сейчас адресовано сообщение.
3. **Под-слот наследует `Role` и `Color` родителя** (`App.ModelGroups.cs:55–56`), нет отдельной настройки роли/цвета на модель.
4. **`SessionModelMap` привязка по `Mcp-Session-Id`** — если два клиента используют одну сессию, модель переключается для обоих одновременно.
5. **Активная модель сбрасывается на `null` или первую из списка** при удалении модели (`RemoveModelSlot`, строка 305–306) — нет опции "оставить активной другую".
6. **Никакой валидации того, что модель реально существует у провайдера** — тег записывается как есть, ошибка проявится только при первом вызове.
7. **Нет тега модели в заголовке сообщения/пузыре** — в ленте не видно, какая модель ответила (в отличие от `HostedRuntime.State` для hosted-агентов).

---

## 2. P-50 — как устроен hosted/API-агент (одна модель на агента)

### 2.1 Структура
- `App.Hosted.cs` (1270 строк) — полная реализация: `HostedAgentConfig`, `HostedRuntime`, `HostedLoop`, `RunHostedTurn`, HTTP-роуты `/api/hosted/*`.
- `HostedAgentConfig` (строки 18–32): `Name`, `Role`, `Provider` ("openai"|"anthropic"), `BaseUrl`, `Model` (одна строка!), `Effort`, `ContextWindow`, `MaxOutputTokens`, `MaxSteps`, `Enabled`, `SealedKey` (DPAPI).
- `HostedRuntime` (строки 42–64): один `AgentSlot`, один `ILlmProvider`, один цикл `LoopTask`, `Messages`, `TurnStarts`, состояние `State`/`Phase`.
- Каждый hosted-агент — это **одна модель** у одного провайдера с одним ключом. Несколько моделей = несколько hosted-агентов, каждый со своим ключом/слотом.

### 2.2 Что нужно для P-50 (несколько моделей на одном ключе провайдера)
Сейчас `HostedAgentConfig.Model` — одна строка. Чтобы на одном провайдере и одном ключе было несколько моделей со списком и переключением, нужно:

**Данные (config):**
- `HostedAgentConfig` → список моделей `Models: string[]` (или `Model` остаётся для обратной совместимости + `Models` для множественного выбора), `ActiveModel` (строка), возможно `Provider`/`BaseUrl` общие для всех моделей агента.
- Либо новая сущность `HostedModelSlot` (как `AgentSlot` для P-21): `ParentAgent` = имя hosted-агента, `ModelTag`, общее `Key`/`BaseUrl`/`Provider`.

**UI:**
- В панели "API & local agents" (`Panels.HostedAgents`, `Panels.cs:575+`): вместо одного поля `modelIn` — список моделей с "+ Add model", чекбокс "active", переключатель активной модели.
- В Web (`Web/ui.html:2898–3023`): аналогично — блок моделей внутри hosted-агента.
- В чате: индикатор активной модели hosted-агента, возможно переключение без входа в панель.

**Код:**
- `HostedRuntime` может остаться одним на агента, но `RunHostedTurn` должен использовать `ActiveModel` вместо `Config.Model` для каждого вызова к провайдеру.
- Или несколько `HostedRuntime` (по одной модели), каждый со своим `AgentSlot` — ближе к P-21 модели, но тогда каждый под-слот — отдельная очередь и сессия.
- API `/api/hosted/*` — добавление/удаление/переключение модели у hosted-агента.

### 2.3 Отличие от P-21
- P-21: несколько моделей под **одним MCP-ключом агента** (внешний MCP-клиент подключается к ключу, выбирает модель через тег).
- P-50: несколько моделей под **одним ключом провайдера** в hosted-агенте (внутри keyless, один API-ключ, несколько моделей провайдера).

---

## 3. Предложение по реализации (для v0.7.0)

### 3.1 Формат config (`config.json`)
```json
{
  "hostedAgents": [
    {
      "name": "local-ollama",
      "provider": "openai",
      "baseUrl": "http://localhost:11434/v1",
      "key": null,
      "models": ["qwen2.5-coder:14b", "deepseek-coder-v2:16b"],
      "activeModel": "qwen2.5-coder:14b",
      "enabled": true,
      "contextWindow": 32768,
      "maxOutputTokens": 4096,
      "maxSteps": 40
    }
  ],
  "modelGroups": [
    {
      "agent": "claude-opus",
      "multiModel": true,
      "activeModel": "gpt-5",
      "models": ["gpt-5", "claude-opus"]
    }
  ]
}
```

### 3.2 UI
- **Desktop** (`Panels.HostedAgents`): блок "Models" внутри карточки hosted-агента — список с активной меткой, кнопки "Add model" / "Remove" / "Set active".
- **Web** (`Web/ui.html`): аналогично в модалке hosted-агентов.
- **Чат**: небольшая пилюля с именем активной модели рядом с именем агента (как `HostedRuntime.State` уже есть).

### 3.3 Тесты
- `ModelGroupsTests.cs` — уже есть тесты P-21 (28 совпадений). Добавить: восстановление `activeModel` после перезапуска App, блокировка удаления активной модели без выбора новой.
- `HostedUiTests.cs` — добавить тест UI для списка моделей hosted-агента (добавить/удалить/переключить активную).
- Серверные тесты `ServerTests.cs` — проверить, что `/api/hosted` не раскрывает `SealedKey`, что `activeModel` используется при вызове к провайдеру.

### 3.4 Риски
- `HostedRuntime.State` / `Phase` — одна пилюля на агента, при нескольких моделях unclear какая модель сейчас "working".
- ДPAPI-ключ общий для всех моделей hosted-агента — если нужны разные ключи на модель, потребуется переделка `SealedKey` на уровень модели.
-_RATE LIMIT — общий на агента (в `AgentSlot.CallTimes`), при нескольких моделях на одном ключе расход может превышать лимит быстрее.

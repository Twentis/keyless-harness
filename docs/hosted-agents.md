# Hosted agents (P-14)

An agent that lives inside keyless and talks to a model over an HTTP API, in the cloud or on this PC. It is a full team member, available whenever keyless runs, with exact context and token numbers and its own model and effort.

## Shape

- A hosted agent is an ordinary `AgentSlot` (own name, colour, inbox, board items, file claims) with `Hosted` set.
- Its loop is an in-process MCP client. Under `SetCurrentAgent(slot)` it calls `HandleRpc(initialize)` once, then `CallTool(name, args, ctx)` for every tool. Confirmations, rate limits, labels, file claims, Stop, B12 and team news behave exactly as for an external agent. There are no new tool paths.
- One turn: `wait_for_user_message` returns messages, then the model runs, its tool calls go through `CallTool`, the results go back, and so on until the model answers without tool calls. That text goes out through `send_message`, unless the model already called `send_message` in this turn. Then the loop waits again.
- Per-turn limits: `maxSteps` tool calls (default 40) and a wall-clock cap. When a limit is hit, the agent sends a short "stopped at the step limit" message.
- Stop button: `CallTool` returns the stop text and the loop ends the turn.
- The tools are all of `TOOLS` except `search_tools` and `execute_code`. Code Mode is for MCP clients; a hosted model gets plain tools.
- The system prompt is `Instructions()`: the same guide and chat context that MCP agents get. It is rebuilt at the start of each turn.

## Config (config.json, `hostedAgents`)

```json
{ "name": "local-qwen", "role": "", "provider": "openai", "baseUrl": "http://localhost:11434/v1",
  "model": "qwen2.5-coder:14b", "effort": null, "contextWindow": 32768, "maxOutputTokens": 4096,
  "maxSteps": 40, "enabled": true, "key": "dpapi:<base64>" }
```

- `provider` is `openai` (any OpenAI-compatible server) or `anthropic`.
- Default `baseUrl`: `https://api.openai.com/v1` for openai and `https://api.anthropic.com` for anthropic. UI presets:
  - OpenRouter: `https://openrouter.ai/api/v1`
  - Ollama: `http://localhost:11434/v1`
  - LM Studio: `http://localhost:1234/v1`
- `effort` is `null`, `low`, `medium` or `high`.
- `key` is protected with Windows DPAPI (`CryptProtectData`, current user, fixed entropy) through P/Invoke, so no new package is needed. It never appears in `Snapshot`, logs, events or `/api`; they only show `hasKey`. On other systems keyless refuses to store a key, and local models without a key still work.

## Providers (`src/KeylessHarness/Llm/`)

The neutral types are in `LlmTypes.cs`. Each provider implements `ILlmProvider.Complete(LlmRequest, CancellationToken) -> LlmReply`.

**OpenAI-compatible**
- Sends `POST {baseUrl}/chat/completions`.
- Tools are sent as `{type:"function", function:{name, description, parameters}}`.
- Tool results are `role:"tool"` messages with `tool_call_id`.
- `effort` becomes `reasoning_effort`. If the server rejects that field with a 400, retry without it and remember for this agent.
- Usage comes from `usage.prompt_tokens`, `usage.completion_tokens` and `usage.prompt_tokens_details.cached_tokens`.
- Images from tools (`view_image`, screenshots) go in a following `user` message as an `image_url` data URL.

**Anthropic**
- Sends `POST {baseUrl}/v1/messages` with `x-api-key` and `anthropic-version: 2023-06-01`.
- `system` is a top-level field. Tools are sent as `{name, description, input_schema}`.
- Tool results are `user` content blocks `{type:"tool_result", tool_use_id, content}`. Images go as image blocks inside the `tool_result`.
- `effort` becomes `thinking {type:"enabled", budget_tokens}` with 2048, 8192 or 24576 tokens, and `max_tokens` must be larger than the budget.
- Assistant turns are replayed from `LlmMsg.Raw` exactly as received. This keeps thinking blocks with their signatures, which Anthropic requires when tools are used.
- Usage comes from `usage.input_tokens`, `usage.output_tokens` and `usage.cache_read_input_tokens`.

**HTTP, both providers**
- One `HttpClient` per agent, built from `SimpleHandler(proxy)`. It uses the P-13 proxy and bypasses it for localhost.
- Timeout 300 s.
- Up to 3 retries on 429 and 5xx, honouring `Retry-After`.
- 401 or 403: state `error`, and the loop pauses until the settings change.
- Network errors: back off from 5 s up to 60 s and keep retrying, so the agent stays available.

## Context and tokens

- The exact context is the provider-reported input tokens of the last reply, shown against `contextWindow`.
- Totals per agent: input, output, cached input and requests. They are saved to config (`usage`) at most once a minute.
- Trimming happens before a request when the last input passed 85 % of `contextWindow`:
  - Drop the oldest whole turns, keeping the system prompt and the current turn.
  - Cut tool results older than the last 3 turns to 2 KB.
  - Post one line to the chat saying the context was trimmed.

## HTTP routes (backend now, UI after group J)

All routes are for this PC only: not over the tunnel, and not for LAN read-only.

- `GET /api/hosted` returns the list without keys, plus live state: `state`, `model`, `context {used, window}`, `usage`, `lastError`.
- `POST /api/hosted` creates or updates an agent with `{name, ..., key?}`. For `key`: missing keeps the old one, `""` removes it, and a string sets a new one.
- `DELETE /api/hosted/{name}`
- `POST /api/hosted/{name}/start` and `POST /api/hosted/{name}/stop`
- `POST /api/hosted/test` with `{provider, baseUrl, key?, name?}` lists the models: `GET /models` for openai, `GET /v1/models` for anthropic. It returns `{ok, models[], error?}`, and uses the saved key of `name` when `key` is missing.

## Who does what

- Lead (claude-opus):
  - `LlmTypes.cs`
  - `App.Secrets.cs` (DPAPI)
  - `App.Hosted.cs` (config, lifecycle, loop, routes, `Snapshot`)
  - `HostedAgentTests` (fake provider: message, tool call, result, reply; Stop; step cap; trimming) and `SecretsTests`
- gemini-neon:
  - `OpenAiProvider.cs` and `AnthropicProvider.cs`
  - `OpenAiProviderTests` and `AnthropicProviderTests`, using a fake `HttpMessageHandler` to check request JSON, response parsing, tool calls, images, usage, the effort mapping and retries
- UI, after group J: a settings panel in Desktop and Web, and a context/tokens pill per agent.

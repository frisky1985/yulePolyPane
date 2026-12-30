# AI provider catalogue and connection test

Status: shipped in v2.35.1
Scope: `PolyPane.Core.Traceability.AiProviderCatalog`, `AiConnectionProbe`,
`AiSettingsDialogViewModel`, `AiSettingsDialog.axaml`, `TraceExplorerViewModel.ShowAiSettingsAsync`.

## Goal

The settings dialog used to ask for a base URL and a model before anything else, which meant
every user had to know their vendor's OpenAI-compatible path and a model id. Now the dialog
starts from a built-in catalogue: pick a provider, and only the API key is left to type.

## Catalogue

`AiProviderCatalog` holds 21 entries in three groups — International (OpenAI, Anthropic,
Gemini, xAI, Mistral, Cohere, Azure), China (DeepSeek, 阿里云百炼, 智谱, Kimi, 火山方舟,
腾讯混元, 百度千帆, 硅基流动, 讯飞星火, MiniMax) and Local & gateway (Ollama, LM Studio,
OpenRouter, custom).

Each entry carries a base URL, a default model, a badge colour and an editable model list.
`RequiresEndpoint` marks the three cases where the address itself carries an account detail —
an Azure resource name, a Volcengine endpoint id, or a fully custom endpoint — and those open
the advanced fields automatically instead of pretending the key is all that is missing.

Anthropic and Gemini are included through their official OpenAI-compatible layers
(`/v1` and `/v1beta/openai/`); both rows say so. Model names age quickly, so the list is a
snapshot and both fields stay editable.

`Match(providerId, baseUrl)` maps a stored configuration back onto an entry: the id wins, the
URL is the fallback for `ai.json` files written before this release.

## Dialog behaviour

- First open without a configuration shows the searchable list; picking a row fills endpoint
  and model, collapses the list into a one-line summary with `Change`, and moves focus to the
  API key.
- `Advanced` holds base URL, model and clickable model chips; it opens by itself for the three
  providers above.
- `provider` is written into `ai.json` as readability metadata only. Projects without it keep
  working, and a configuration pointing at a private gateway simply matches nothing.

## Connection test

`AiConnectionProbe` sends one minimal `chat/completions` request through the existing
`OpenAiChatClient`, so request shape, auth header and error mapping are the same as the real
assistant. The dialog wraps it in a 20 second timeout and shows either
`OK · <model> answered in N ms` or the service's own message (`401 Unauthorized: bad key`).
When the key box is empty but a key is stored, the probe reads the encrypted store instead of
asking the user to retype it.

## Boundaries

- The catalogue is a built-in snapshot; nothing is fetched at runtime, so a brand-new vendor
  needs a release (or the custom endpoint).
- Azure and Volcengine still need a typed resource name or endpoint id by design.
- The test proves connectivity, model name and credentials; it does not score answer quality.

## Verification

- 708 tests green (Core 629, App 79, 1 platform-skipped), 0 warnings.
- Core: 8 catalogue tests (unique ids, absolute http(s) endpoints, notes for placeholders,
  default models, group order, id/URL matching).
- App: 15 dialog tests (fill on select, auto-expand, loopback without a key, remote still needs
  one, reopen on the stored provider, filtering, test success/failure/stored key, change back)
  plus one `[AvaloniaFact]` smoke test that loads the real XAML, binds 21 rows and applies a
  selection.
- The App test assembly now disables test parallelization: Avalonia headless owns one
  dispatcher, and concurrent collections raced in the compositor render loop during cleanup.
- Visual evidence is isomorphic Chromium rendering of the same layout
  (`artifacts/ai-providers/demo.html` + state screenshots); the Avalonia dialog itself was not
  rendered on a real display, so the AGENTS.md UI gate remains open for this change.

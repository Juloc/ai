# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Moved to base 1.2.0. Every service of the areas User and Admin now says `[Tool]` or `[NoTool("reason")]` (TOOL-01): only the overview, the usage and the model list are tools; everything with keys, apps, providers, the MCP door or a step-up is not. Blocks, deletes and the Codex sign-out say `Danger.Dangerous` (SVC-02).
- "AI on" and "Turn on" run after the password confirmation with one press (the base's resume of a post after a proof).

## 0.1.0 (2026-12-02)

The first release of the AI gateway of the family. Built on base 1.1.2.

### The gateway

- Providers: OpenAI, Anthropic, OpenRouter (free models marked, not trusted) and the Codex bridge in its own container with ChatGPT device sign-in and self-test; the switch, the keys (encrypted), test, the model list, the reserve for the owner.
- Apps with one key, scopes, budgets, rate, allowed models, files, fallback model; usage per app and per person; `/api/ai/v1/models`, `/chat` (whole or stream) and `/usage` with the contract of the JulOS gateway; PDFs.

### The door for AI agents and the move to base 1.1

- **MCP door for your AI agents** (`/mcp`, `POST /api/mcp/v1`): a key per client (256 bit, hashed, shown once, optional end date, block, new key, delete), a master switch that is off at the start, wrong keys locked per address before any comparison, 120 calls a minute per client, and a history of client, tool and result code (never arguments or answers).
- **Tools of JulOS as the first source:** connected with the base's "Connect to another app" (right `tools`); the tools appear as `julos.<name>`, JulOS decides levels, shares and limits and its answers and errors pass through unchanged. Checked end to end against a real JulOS.
- **Made on base 1.1:** the Lavender look, the base's granting half of connect (the centre gets its `apps.manage` key from the base's consent page and `/settings/connected-apps`) and asking half, `BasePageSet.Ai` left out, the layout by topic. The own stopgaps (connect pages and tables, the own asking half, `Problem.cs`) are gone; migration 006 drops the old tables.
- Changed with it: the key of the centre is a connected app of the base and no longer an entry of the app list; `apps.manage` is no scope of an entry. The inner-address and local-network options of the JulOS source are gone (the base's guard covers private addresses).

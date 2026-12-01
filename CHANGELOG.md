# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Providers: OpenAI, Anthropic, OpenRouter (free models marked, not trusted) and the Codex bridge in its own container with ChatGPT device sign-in and self-test; the switch, the keys (encrypted), test, the model list, the reserve for the owner.
- Apps with one key, scopes, budgets, rate, allowed models, files, fallback model; usage per app and per person; `/api/ai/v1/models`, `/chat` (whole or stream) and `/usage` with the contract of the JulOS gateway; PDFs.

## 0.1.0

- Made from base 1.0.2 with `new-app.sh`.

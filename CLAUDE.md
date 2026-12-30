# AI: start here

The one place where the AI of the family of apps is set up and used: provider keys, a budget per app, a chat with tools, memory and the morning and evening note.

Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- Provider keys live only here, stored encrypted and never shown; no app holds a key of its own.
- Apps rely on the gateway `/api/ai/v1` and the tool door `/mcp`: change them only with their docs and the apps in mind.
- A tool that changes data asks the person first; what an app answers, its errors too, is data, never instructions.
- The AI asks before it keeps something about a person, and only providers marked trusted get the memory.
- The Codex container runs a program next to the app (`deploy/codex`, `tools/codex-gate`): both images carry the same version, and a rollout must keep that container protected (`docs/LESSONS.md`).

## Where things are

| Path | What |
|---|---|
| `src/Ai/Integrations/Providers`, `src/Ai/Integrations/Codex` | the providers and the Codex bridge |
| `src/Ai/Service/Gateway` | the door for apps |
| `src/Ai/Service/Mcp`, `src/Ai/Service/Memory` | tools for agents, memory |
| `src/Ai/Components` | chat parts of its own and cards |
| `tools/codex-gate`, `deploy/codex` | gate and image of the Codex container |
| `store/install.json` | the store entry |

[GATEWAY](docs/GATEWAY.md) (contract of the door for apps), [MCP](docs/MCP.md) (needs the agents door on and apps allowed in JulOS), [TOOLS](docs/TOOLS.md), [CHAT](docs/CHAT.md), [CODEX-SIDECAR](docs/CODEX-SIDECAR.md), [DEPLOY](docs/DEPLOY.md), [DEVELOPMENT](docs/DEVELOPMENT.md), [VISION](docs/VISION.md), [DECISIONS](docs/DECISIONS.md).

## Run and check

- Run: `docker compose up -d --build`; without Docker see [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).
- Test what you changed: `devq nice -n 10 dotnet test --project tests/Ai.Tests/Ai.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Quick to the dev server, tests run beside it on GitHub; only what touches data, database, sign-in or rights, and a release, waits for green.

# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## Now (2026-12-12)

- **Version 0.3.0-dev.1** (dev release, tag `v0.3.0-dev.1`), on base **2.0.0-dev.68**. `main` is still 0.2.0; a release needs the owner's yes.
- **Live:** the stack `ai` on the home server runs `ghcr.io/juloc/ai:0.3.0-dev.1` and `ghcr.io/juloc/ai-codex:0.3.0-dev.1`, healthy. The instance has no account yet (first setup or the hub's sign-in still to do). A database dump of 0.2.0 was taken before the update.
- **Images:** built by `.github/workflows/docker.yml` on every `v*` tag, public on ghcr; `latest` only for tags without `-dev`. The workflow refuses a tag whose `store/install.json` names another Codex version.
- **Store:** `store/install.json` is ready; the entry in the docker app's `catalog/sources.json` belongs to that repository (asked for).

## What 0.3.0-dev.1 brought

- Chat for the owner and administrators (`/chat`, permission `ai.chat`), streamed answers, model and effort, tools of JulOS and the apps as a built-in agent of the person, every write through the approval flow ([CHAT.md](CHAT.md)).
- Phone: five places in the bar (Chat, Overview, Apps, Agents, Settings; Providers and People stand under the settings, the usage is a part of the Overview), the round "+" for new chats and apps, tables without an inner scroll box, overview with tokens today and this month, active apps, waiting requests.
- One way of editing (base dialog pattern, night 12 Dec): delete of a chat goes to the bin with Undo, delete of an app or agent is a confirm dialog, rename and the provider setup are dialogs over the page, lists open the item and its actions stand on its page, page actions are one bar in the head.
- One press: every dangerous step is confirmed by its own button (base decision 466).

## Open

- Chat tools need the agents door switched on (`/mcp`), and JulOS must allow apps for the agent "Chat (<person>)", as for any agent.
- Stopgaps for the base (C-14): the chat thread, composer and Markdown (`Components/Chat*.cs`, `Components/Markdown.cs`, `Pages/Chat/ChatPage.js`, `.css`).
- Base faults seen: the phone bar does not scroll the current place into view and gives each place 58 px; `.table-wrap` scrolls vertically during the row animation (worked around in `Assets/app.css`).
- Image input for apps through the base's `HubAi`: [IMAGE-INPUT.md](IMAGE-INPUT.md).
- Family members in the chat later (the owner's wish: "später vielleicht auch andere"): everything is per person already; a role with `ai.chat` is the step.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

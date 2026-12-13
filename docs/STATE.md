# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## Now (2026-12-13)

- **0.4.0 is release-ready on `dev`**, on base **2.0.0-dev.71**. It carries the user test fixes and the family patterns: dialogs over the page, a chat bin with Undo, provider rows, and settings as one page. The release (dev into main, tag, GitHub Release) is run by the coordinator after the owner's night order.
- **Live:** the stack `ai` runs `ghcr.io/juloc/ai:0.3.0-dev.1`. The instance has no account yet: the first sign-in (first setup or the hub) is the owner's. The way back is image `0.3.0-dev.1` plus a dump taken before the update.
- **Migration 015** (the chat bin) was tested on a copy of the live database.
- **Next (plans, not built):** the life agent ([VISION.md](VISION.md)): memory and goals, a morning overview and an evening look back, suggestion cards, a trusted provider, mail ([MAIL-PLAN.md](MAIL-PLAN.md)), health, finance patterns, and quests.

## Open

- Chat tools need the agents door switched on (`/mcp`), and JulOS must allow apps for the agent "Chat (<person>)", as for any agent.
- Stopgaps for the base (C-14): the chat thread, composer and Markdown (`Components/Chat*.cs`, `Components/Markdown.cs`, `Pages/Chat/ChatPage.js`, `.css`).
- Open findings of the user test (small): 28 (test provider has no card, development only); not checked locally: chat tools and approvals end to end (needs JulOS), real providers, the JulOS desk window.
- Image input for apps through the base's `HubAi`: [IMAGE-INPUT.md](IMAGE-INPUT.md).
- Family members in the chat later (the owner's wish: "später vielleicht auch andere"): everything is per person already; a role with `ai.chat` is the step.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

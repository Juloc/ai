# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## Now (2026-12-13)

- **0.5.0 is released** (tag `v0.5.0`, 13 Dec, the owner's yes): memory and goals, the morning and evening note, base 2.0.0. **Live runs 0.4.0** until the coordinator deploys; migrations 016 and 017 are new, take a dump first; the way back is image 0.4.0 plus that dump. The instance has no account yet: the first sign-in (first setup or the hub) is the owner's.
- **Development moved to Debian in WSL** (13 Dec). `dev` is on base **2.0.0** (release).
- **Memory and goals are built** ([MEMORY-PLAN.md](MEMORY-PLAN.md), the owner's yes on the mockup, 13 Dec): the card in the chat, the page `/memory`, use in the chat for trusted providers only, the switch on the provider dialog.
- **Next:** the morning overview and evening look back ([OVERVIEW-PLAN.md](OVERVIEW-PLAN.md)), after the owner's answers.
- **Migration 015** (the chat bin) was tested on a copy of the live database.
- **Later (plans, not built):** the life agent ([VISION.md](VISION.md)): memory and goals, a morning overview and an evening look back, suggestion cards, a trusted provider, mail ([MAIL-PLAN.md](MAIL-PLAN.md)), health, finance patterns, and quests.

## Open

- **No release while any stopgap is in the app** (the owner, 13 Dec; dev pre-releases allowed). The one left is the chat part (`Components/ChatFrame.cs`, `ChatThread.cs`, `Markdown.cs`, `Pages/Chat/ChatPage.js`, `.css`); the base chief has the list and builds a proper chat part, then this app switches and deletes its own.

- **Coming from base (family search):** an `embed` route in the gateway (`POST /api/ai/v1/embed`, app key, scope `ai`), local e5-small baked into the image plus OpenAI text-embedding-3-small from a trusted provider only; agreed with the base chief, see base `docs/PLAN-SEARCH.md` §10. Nothing built until base sends the slice.

- Chat tools need the agents door switched on (`/mcp`), and JulOS must allow apps for the agent "Chat (<person>)", as for any agent.
- Open findings of the user test (small): 28 (test provider has no card, development only); not checked locally: chat tools and approvals end to end (needs JulOS), real providers, the JulOS desk window.
- Image input for apps through the base's `HubAi`: [IMAGE-INPUT.md](IMAGE-INPUT.md).
- Family members in the chat later (the owner's wish: "später vielleicht auch andere"): everything is per person already; a role with `ai.chat` is the step.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

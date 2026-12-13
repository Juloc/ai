# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## Moved to the dev VM (2026-12-13, 18:00)

All work is on GitHub; nothing runs. Branches (none merged into dev):
- `fix/bundle` (**WIP**): the five review-fix branches merged together plus the fixes of a read-only diff gate per branch. **Not built, not tested.** Next: `check.sh --quick`, then the full check, then merge into dev. The single branches `fix/core-review`, `fix/mcp-door`, `fix/gateway`, `fix/providers`, `fix/chat-memory-ui` are already inside it (delete them after the merge).
- `feature/suggest` (**WIP**): suggestion cards (migration 018), 3 commits; the builder stopped while writing docs. Next: finish docs, read the diff, check, merge after `fix/bundle`. End-to-end test waits for JulOS's card side on JulOS dev.
- Wave 2 after the cards (same files): C-1 (the daily note is not passed to "Im Chat weiterreden"), C-2..C-5, C-13, N-1..N-3, N-5, N-6, N-11, M-1, M-3 (ask JulOS: does a gone request get a statement?), M-5..M-7, M-11, M-15, the ChatEngine part of G-5.
- Owner decisions open: G-3, G-4, G-6, P-8, P-9 (findings judged "documented design"; fix only on his word).
- Waiting on base: the chat part (the one stopgap, no release before), the embed slice.
- 0.5.0 is released, not deployed (held for the base chat part).
- Only on the old PC, not needed: the review notes (findings, verdicts) in a session scratch folder; the review fixes they led to are all in `fix/bundle`.

## Now (2026-12-13)

- **Released:** 0.5.0 (tag `v0.5.0`, the owner's yes before his no-stopgap order): memory and goals, the morning and evening note, base 2.0.0. **Live runs 0.4.0**; 0.5.0 is NOT deployed: held until the chat part from base is in, then one bundled deploy (migrations 016, 017: dump first; way back image 0.4.0 plus dump). The live instance has no account yet: the first sign-in is the owner's.
- **Build phase (the owner, 13 Dec):** build on `dev`, no version approvals, few tags; he guards the user concept and a clean split of logic, data and look. Design pictures go to the coordinator.
- **Ready for release:** nothing new on `dev` since 0.5.0 except the Markdown test limit (guards growth, 30 s) and docs. Blocked anyway by the chat stopgap (below).
- **Next:** the chat part from base (then delete the stopgap); the `embed` route when base sends its slice; suggestion cards (VISION step 4, [SUGGEST-PLAN.md](SUGGEST-PLAN.md)) are built on `feature/suggest` against the final JulOS contract, checked with a fake JulOS only; the real JulOS route is not there yet.
- **Later (plans, not built):** [VISION.md](VISION.md) steps 5 to 7: mail ([MAIL-PLAN.md](MAIL-PLAN.md)) and health as sources, weekly quests to life, patterns and savings goals; each waits for the other app's tools.

## Open

- **No release while any stopgap is in the app** (the owner, 13 Dec; dev pre-releases allowed). The one left is the chat part (`Components/ChatFrame.cs`, `ChatThread.cs`, `Markdown.cs`, `Pages/Chat/ChatPage.js`, `.css`); the base chief has the list and builds a proper chat part, then this app switches and deletes its own.

- **Coming from base (family search):** an `embed` route in the gateway (`POST /api/ai/v1/embed`, app key, scope `ai`), local e5-small baked into the image plus OpenAI text-embedding-3-small from a trusted provider only; agreed with the base chief, see base `docs/PLAN-SEARCH.md` §10. Nothing built until base sends the slice.

- Chat tools need the agents door switched on (`/mcp`), and JulOS must allow apps for the agent "Chat (<person>)", as for any agent.
- Open findings of the user test (small): 28 (test provider has no card, development only); not checked locally: chat tools and approvals end to end (needs JulOS), real providers, the JulOS desk window.
- Image input for apps through the base's `HubAi`: [IMAGE-INPUT.md](IMAGE-INPUT.md).
- Family members in the chat later (the owner's wish: "später vielleicht auch andere"): everything is per person already; a role with `ai.chat` is the step.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

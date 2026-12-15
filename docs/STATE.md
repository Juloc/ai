# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## One-click install from the JulOS store (2026-12-15, 00:05)

The owner's order of 14 Dec: the AI app installs with one click from the JulOS store, with no own account, no codes and no hand connects. **Done as dev release `v0.6.0-dev.1`** (GitHub pre-release; images built), full tests green on GitHub.
- The AI app links itself to JulOS at the first start (base InstallLink), hands JulOS a key with `apps.manage` (`HubHandoverWorker`, `POST {hub}/api/ai/v1/handover`), takes the apps from `GET {hub}/api/tools/v1/apps` and calls them with the statement alone. Transient tool results (mail) are not kept in the chat. Base 2.0.1-dev.22 (decisions 751-753 there). JulOS side: v1.0.1-dev.2.
- **Before Install:** JulOS v1.0.1-dev.2 on the server; every app with tools on base >= 2.0.1-dev.22 and updated; the old live AI stack 0.4.0 (no account, no data) removed or another address. The coordinator has these.
- **After Install:** the owner signs in through JulOS and pastes the provider key once on `/providers`.
- Not tried against the real server; only fakes and GitHub tests. Open low point in base: unlinking the hub does not revoke the own-key row.

## Still open from 13 Dec

- **`feature/suggest`** (pushed, draft PR #4 into dev, **red on GitHub**, run 49170395050): suggestion cards (migration 018), with dev merged in; it compiles now. Two defects fixed by the builder: arguments longer than the card shows are refused (`too_long`), and a waiting card runs only its stored arguments (`arguments_mismatch`). **Next, in this order:** (1) the SuggestTests that time out (`OperationCanceledException` at lines 246, 291, 357, 437: a press or the worker never finishes; look at `ApprovedRun`/`SuggestionApprovals` after the merge with the bundle first); (2) line 552-568: the stored title is "Zug buchen morgen" where the test expects "Zug buchen", and `arguments::text` comes back with keys in jsonb order (compare parsed JSON, not text); (3) `StatementTests` line 822 (the worker finishes a begun run on shutdown) fails only on this branch, so the cards' worker change broke it. Then GitHub green, merge into dev, delete the branch. End-to-end test waits for JulOS's card side.
- Wave 2 after the cards (same files): C-1 (the daily note is not passed to "Im Chat weiterreden"), C-2..C-5, C-13, N-1..N-3, N-5, N-6, N-11, M-1, M-3 (ask JulOS: does a gone request get a statement?), M-5..M-7, M-11, M-15, the ChatEngine part of G-5.
- Owner decisions open: G-3, G-4, G-6, P-8, P-9 (findings judged "documented design"; fix only on his word).
- Waiting on base: the chat part (the one stopgap, no release before), the embed slice.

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

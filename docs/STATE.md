# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## Order, what is left, the app chooses (2026-12-24, branches feature/app-choice and feature/app-presets)

Plan: [CLAUDE-BRIDGE-PLAN.md](CLAUDE-BRIDGE-PLAN.md) sections 2 to 4. Built: the server side (order per app, `ReadRoom`, `SetAppOrder`, `SetProviderAmount`, `GET /purposes` and `PUT /purposes/{key}/model`, migration 031) and, on feature/app-presets, the app's page (presets with migration 033, tasks, release; docs/GATEWAY.md "The app's page"). Open: the pages of the providers and usage, the base part for apps (`HubAi`, card). Not tried with a real key or the real ChatGPT plan.

## Pictures and speech (2026-12-22)

Plan: [MEDIA-PLAN.md](MEDIA-PLAN.md) (pictures by Codex, speech by OpenRouter, one model per task, large jobs). The proof of the pictures is good (section 2 there). Built: speech through the gateway (S1, off for every app, not tried with a real key) and pictures through the gateway (S3: the call of the Codex bridge and the way `/images`, off for every app, not tried as a whole with the real program). The app page sets the picture and speech limits of an app (card "Bilder und Stimmen") and one model per task (a card per task under "Wer macht was", S5: `PUT /api/ai/v1/purposes`, `purpose` in the calls); no app sends purposes yet (S6, base). Open in S4: usage, models and providers page (paid voices switch), which the owner sees as pictures first.

## Merging into dev (2026-12-21)

A branch goes into `dev` only through `tools/merge-dev.sh` of the agent rules (`docs/WORKING-RULES.md` rule 11): it needs the full GitHub check green for exactly the commit that lands on `dev`. First real run: 0bda16b, GitHub run 50761028093. A red run was not tried against GitHub; the script's own tests cover it (a "failure" printed with exit 0 merges nothing).

## Live and on dev (2026-12-21)

- Dev releases `v0.6.0-dev.6` (agent access with one tap, JulOS connect on /mcp), `dev.7` (an app's tools named by its JulOS id: `finance_`), `dev.8` (the morning overview also reads Mail's read-only `digest`). Which of them is live, the coordinator deploys and knows; dev.8 was not tried with the real Mail.

## One-click install from the JulOS store (2026-12-15, 00:05)

The owner's order of 14 Dec: the AI app installs with one click from the JulOS store, with no own account, no codes and no hand connects. **Done as dev release `v0.6.0-dev.1`** (GitHub pre-release; images built), full tests green on GitHub.
- The AI app links itself to JulOS at the first start (base InstallLink), hands JulOS a key with `apps.manage` (`HubHandoverWorker`, `POST {hub}/api/ai/v1/handover`), takes the apps from `GET {hub}/api/tools/v1/apps` and calls them with the statement alone. Transient tool results (mail) are not kept in the chat. Base 2.0.1-dev.22 (decisions 751-753 there). JulOS side: v1.0.1-dev.2.
- **Before Install:** JulOS v1.0.1-dev.2 on the server; every app with tools on base >= 2.0.1-dev.22 and updated; the old live AI stack 0.4.0 (no account, no data) removed or another address. The coordinator has these.
- **After Install:** the owner signs in through JulOS and pastes the provider key once on `/providers`.
- Not tried against the real server; only fakes and GitHub tests. Open low point in base: unlinking the hub does not revoke the own-key row.

## Outside data (2026-12-16)

Dev release `v0.6.0-dev.4` (GitHub run 49694527979 green, images built): an app's answer, also its own error text, reaches the model as `<outside-data source="app/tool">`, with a rule in the chat's and the note's system prompt; the note still offers only `suggest`. Not tried with a real model.

## Base 2.0.1-dev.38 (2026-12-16, 01:00)

Dev release `v0.6.0-dev.3` (GitHub run 49671959198 green, images built): re-link from the same hub (base decision 777), no step-up page (a critical step asks "Wirklich?" in place). Stopgap: `tests/Ai.Tests/Press.cs` presses a critical step by reflection, because base has no public test seam (asked of the base chief); drop it when base has one. **Next (agreed with the base chief, build in base on a branch from origin/dev):** (1) a public test-kit press for one call (`ConfirmByButton` stays internal, InternalsVisibleTo for the kit), with a test that it serves one call and that no app code can press; (2) a kit whose start throws disposes its host and pool first; CHANGELOG 2.0.1-dev.39, a decision, a GUIDE line, check-gh green. CI starts its PostgreSQL by hand with 400 connections and more inotify watchers. Not tried against the live JulOS.

## Still open from 13 Dec

- **Suggestion cards merged into dev (15 Dec, `36d3650`, GitHub run 49486571518 green, PR #4 merged).** The red tests had five causes: the fake JulOS had no `GET apps`, written arguments were compared as text (jsonb key order), the test expected the uncleaned title, `memory_propose` counted as an app write tool, and a stopping worker began the cards' turn. Open: a card for an app from JulOS's own list asks `GET apps` without client headers; whether the real JulOS answers is not known. End-to-end test waits for JulOS's card side. The build workflow can now be started by hand (`gh workflow run build.yml --ref <branch>`).
- Wave 2 after the cards (same files): C-1 (the daily note is not passed to "Im Chat weiterreden"), C-2..C-5, C-13, N-1..N-3, N-5, N-6, N-11, M-1, M-3 (ask JulOS: does a gone request get a statement?), M-5..M-7, M-11, M-15, the ChatEngine part of G-5.
- **Design choices D-1..D-8 (15 Dec, they replaced the lost review ids G-3, G-4, G-6, P-8, P-9):** decided as recommended and recorded in the last eight lines of `docs/DECISIONS.md`; D-1, D-2, D-4, D-5, D-6 are built and in the dev release `v0.6.0-dev.2` (GitHub run 49622200738 green, image built; usage page looked at 375 and 1440, light and dark; not tried against the real JulOS or a real Codex), D-3, D-7, D-8 stay as built. Waiting on base: the chat part (the one stopgap, no release before), the embed slice.

## Now (2026-12-13)

- **Released:** 0.5.0 (tag `v0.5.0`, the owner's yes before his no-stopgap order): memory and goals, the morning and evening note, base 2.0.0. **Live runs 0.4.0**; 0.5.0 is NOT deployed: held until the chat part from base is in, then one bundled deploy (migrations 016, 017: dump first; way back image 0.4.0 plus dump). The live instance has no account yet: the first sign-in is the owner's.
- **Build phase (the owner, 13 Dec):** build on `dev`, no version approvals, few tags; he guards the user concept and a clean split of logic, data and look. Design pictures go to the coordinator.
- **Ready for release:** nothing new on `dev` since 0.5.0 except the Markdown test limit (guards growth, 30 s) and docs. Blocked anyway by the chat stopgap (below).
- **Next:** the chat part from base (then delete the stopgap); the `embed` route when base sends its slice; suggestion cards (VISION step 4, [SUGGEST-PLAN.md](SUGGEST-PLAN.md)) are on dev against the final JulOS contract, checked with a fake JulOS only; the real JulOS route is not there yet.
- **Later (plans, not built):** [VISION.md](VISION.md) steps 5 to 7: mail ([MAIL-PLAN.md](MAIL-PLAN.md)) and health as sources, weekly quests to life, patterns and savings goals; each waits for the other app's tools.

## Open

- **No release while any stopgap is in the app** (the owner, 13 Dec; dev pre-releases allowed). The one left is the chat part (`Components/ChatFrame.cs`, `ChatThread.cs`, `Markdown.cs`, `Pages/Chat/ChatPage.js`, `.css`); the base chief has the list and builds a proper chat part, then this app switches and deletes its own.

- **Coming from base (family search):** an `embed` route in the gateway (`POST /api/ai/v1/embed`, app key, scope `ai`), local e5-small baked into the image plus OpenAI text-embedding-3-small from a trusted provider only; agreed with the base chief, see base `docs/PLAN-SEARCH.md` §10. Nothing built until base sends the slice.

- Chat tools need the agents door switched on (`/mcp`), and JulOS must allow apps for the agent "Chat (<person>)", as for any agent.
- Open findings of the user test (small): 28 (test provider has no card, development only); not checked locally: chat tools and approvals end to end (needs JulOS), real providers, the JulOS desk window.
- Image input for apps through the base's `HubAi`: [IMAGE-INPUT.md](IMAGE-INPUT.md).
- Family members: the role `member` (`ai.chat` only: own chat, memory, daily note, personal settings) exists and is the last role of the list, so JulOS gives it to a new person. Not tried against the real JulOS.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

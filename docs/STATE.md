# State (hand-over page)

Short on purpose (C-22). History goes to `CHANGELOG.md` and `docs/DECISIONS.md`.

## One-click install from the JulOS store (2026-12-15, 00:05)

The owner's order of 14 Dec: the AI app installs with one click from the JulOS store, with no own account, no codes and no hand connects. **Done as dev release `v0.6.0-dev.1`** (GitHub pre-release; images built), full tests green on GitHub.
- The AI app links itself to JulOS at the first start (base InstallLink), hands JulOS a key with `apps.manage` (`HubHandoverWorker`, `POST {hub}/api/ai/v1/handover`), takes the apps from `GET {hub}/api/tools/v1/apps` and calls them with the statement alone. Transient tool results (mail) are not kept in the chat. Base 2.0.1-dev.22 (decisions 751-753 there). JulOS side: v1.0.1-dev.2.
- **Before Install:** JulOS v1.0.1-dev.2 on the server; every app with tools on base >= 2.0.1-dev.22 and updated; the old live AI stack 0.4.0 (no account, no data) removed or another address. The coordinator has these.
- **After Install:** the owner signs in through JulOS and pastes the provider key once on `/providers`.
- Not tried against the real server; only fakes and GitHub tests. Open low point in base: unlinking the hub does not revoke the own-key row.

## Still open from 13 Dec

- **Suggestion cards merged into dev (15 Dec, `36d3650`, GitHub run 49486571518 green, PR #4 merged).** The red tests had five causes: the fake JulOS had no `GET apps`, written arguments were compared as text (jsonb key order), the test expected the uncleaned title, `memory_propose` counted as an app write tool, and a stopping worker began the cards' turn. Open: a card for an app from JulOS's own list asks `GET apps` without client headers; whether the real JulOS answers is not known. End-to-end test waits for JulOS's card side. The build workflow can now be started by hand (`gh workflow run build.yml --ref <branch>`).
- Wave 2 after the cards (same files): C-1 (the daily note is not passed to "Im Chat weiterreden"), C-2..C-5, C-13, N-1..N-3, N-5, N-6, N-11, M-1, M-3 (ask JulOS: does a gone request get a statement?), M-5..M-7, M-11, M-15, the ChatEngine part of G-5.
- Owner decisions open: the design choices D-1..D-8 below (they replace the lost review ids G-3, G-4, G-6, P-8, P-9).

## Design choices for the owner (read again 2026-12-15)

Behaviour that works as built but can hurt in practice. Nothing is changed before his word. Recommendation first.

- **D-1 No token limit for a connected app** (`Logic/Apps/ConnectAiKeys.cs:25`, docs/GATEWAY.md). An app that connects gets a key with no day or month limit, only 30 calls a minute and the trusted providers. Risk: an app in a loop burns paid API tokens for days; the 80 % warning never fires without a limit. Options: a modest default month limit he raises on purpose, with the 80 % notice (rec.); keep, with a "no limit" mark on the apps page; only Codex by default.
- **D-2 An approval never expires** (`Integrations/Apps/ApprovalFlow.cs:22,36`, docs/MCP.md "Wait inside the call"). A write waiting for his yes waits for ever and then runs with the values of back then. Risk: he taps "Allow" days later on a mail or booking that no longer fits. Options: end it as expired after 24 hours (rec.); show its age on the card; keep.
- **D-3 The app decides what is dangerous** (`ApprovalFlow.cs:93`, docs/MCP.md, DECISIONS 40). Whether a write needs the second factor comes from the app's own label; a routine write may be allowed for the chat for 24 hours; the preview text comes unchecked from the app. Risk: a tool labelled too low gets a plain tap, and the chat yes covers a day of similar writes. Options: keep, he builds the apps and base labels the tools (rec.); shorten the chat yes to 4 hours; his own list of tools that always ask.
- **D-4 Wrong keys lock out the whole address** (`Logic/Gateway/GatewayAccess.cs:16-20`, docs/GATEWAY.md). After 20 wrong or missing keys in a minute every request from that address is refused, right keys too, with "rate_limited". Risk: behind the proxy all apps can share one address, so one app with an old key locks Mail, Finance and To-Do out of the AI. Options: a known right key always passes, only wrong keys are counted (rec.); keep with a warning when the trusted-proxy setting is empty; keep.
- **D-5 The fallback model may cost money** (`Service/Gateway/GatewayServices.cs:92,253`, `Logic/Gateway/CodexReserve.cs`, DECISIONS 10, 12). When Codex is at its reserve an app with a fallback model (none by default) switches quietly to it, often a paid API; the budget counts tokens, not money; when the plan reading fails nothing is held back. Risk: quiet API bills at 70 % of the plan. Options: mark each fallback in the usage view and send a notice (rec.); count money per provider; keep.
- **D-6 Codex down shows nowhere** (`Service/Gateway/GatewayServices.cs:232`, `Integrations/Codex/CodexSelfTest.cs`, docs/CODEX-SIDECAR.md). Codex serves apps only while its self-test is green and under 36 hours old; a lost ChatGPT sign-in gives 503; the fallback does not cover these. Risk: after a restart or an expired sign-in every app that uses Codex fails and he only sees the apps' own errors. Options: a notice through base notifications to JulOS when Codex is not ready (rec.); also let the fallback cover it; keep.
- **D-7 Every app on JulOS's list is a tool source** (`Integrations/Apps/AppSource.cs:84-95`, docs/MCP.md). An app JulOS lists is called by the chat with JulOS's statement alone, no tick here. Risk: a newly linked app's tools reach his chat at once. Options: keep, it is the one-click order of 14 Dec and JulOS's levels decide (rec.); show the apps the chat sees on the chat page; a tick per app.
- **D-8 The system door may loosen without proof** (`Service/Apps/AppServices.cs:179`, docs/GATEWAY.md "The system door"). A change through JulOS's centre key may give an app more models or budget with no step-up here; on the app page loosening needs a proof. Risk: whatever holds the centre key can widen an app quietly. Options: keep, he confirms at the centre and asked for no repeated prompts (rec.); a line in the audit page for each loosening; cap what the door may loosen.
- Doubtful, not a choice: a request with no key counts as a wrong try (`GatewayAccess.cs:18`), so a health check without a key can feed D-4.
- Waiting on base: the chat part (the one stopgap, no release before), the embed slice.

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
- Family members in the chat later (the owner's wish: "später vielleicht auch andere"): everything is per person already; a role with `ai.chat` is the step.
- The live stack publishes port 8108 on all interfaces (from before); behind the proxy it could be bound to 127.0.0.1.

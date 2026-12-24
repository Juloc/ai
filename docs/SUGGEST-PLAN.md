# Suggestion cards (step 4 of VISION.md)

The AI proposes a concrete step as a card ("Aufgabe anlegen: Zug buchen, morgen" with a button); the press is the confirmation (the owner's answer of 13 Dec: in the chat and in the morning note, the press creates it directly, no second JulOS approval). Built (see "Built state") on `feature/suggest` against the final JulOS contract of the JulOS chief (13 Dec). The real JulOS does not have the card route yet: everything here was checked with a fake JulOS only (see "Built state").

## What a card is

- Made from a write tool of a connected app that the person may use (first: To-Do `add_item`, Calendar `add_entry`), with the exact arguments, a short title and the app's own preview.
- The model never runs the write. In the chat it calls a built-in tool `suggest(tool, arguments)`, like `memory_propose`; in the morning note the note may carry at most three suggestions. Both store the card as data (`suggestions`: id, user_id, source chat or note, app, tool, arguments, preview, state proposed/done/declined/failed, created_at), every statement filtered by the person (DATA-03).
- The card shows the app, the title, the preview and two buttons: the action ("Anlegen") and "Nein". The press is a POST of the person's own session (SEC-04); what runs is what the card stored, never what the browser sends. Once only: proposed to done or failed in one conditional update.
- A dangerous tool (the app marks it `destructiveHint`, or `_meta.outside`: it gives something out) never becomes a card; it stays with the JulOS approval. A tool that only goes out because nobody said so (docs/MCP.md, "What goes out") is still a card: the press is then no yes at JulOS, the card waits for the person on its sheet.

## The JulOS side (the final contract of the JulOS chief, 13 Dec)

- **The press** is sent to JulOS as a proposal of the card caller: `POST /api/tools/v1/proposals` WITHOUT `X-Tool-Client` headers (a card has no client), body `{sub, app, kind: "card", tool, title, danger, arguments, preview, card: {id (uuid), confirmedAt (ISO UTC)}}`. Answer `201 {proposal, state: "approved"|"waiting", notified}`. The card id is the id of the suggestion here; `confirmedAt` is the moment of the press.
- **Errors** (JulOS's usual shape `{error: {code, message}}`): `409 card_used`, `400 card_stale` (more than 60 s old or more than 5 s ahead), `403 not_permitted`, `400 bad_request`, `400 critical_refused`. None of them runs anything: the card fails with that code. Over 30 an hour, the person's switch off (JulOS settings, Personal, AI; on by default) or `danger: "dangerous"` is NOT an error: the answer is `waiting` (the normal approval).
- **approved:** `POST /api/tools/v1/statement {sub, app, kind: "card", tool, arguments, proposal}` without `X-Tool-Client` (mode approved; the arguments must equal the card's, else 409), the call of the app once, then `end` as for any approval. **waiting:** the normal path: the card waits and the worker goes the steps `gone`, `GET /proposals/{id}`, `values`, statement, call, `end`.
- **A statement for a card never carries `stp`:** an app refuses a really dangerous tool (`step_up_needed`); the card is then failed ("Konnte nicht angelegt werden").
- JulOS's history shows "Bestätigt in der KI-App" (`tool.card`). No app and no base contract changes.
- *Assumption, not in the contract text:* the follow-up calls of a waiting card (`gone`, `GET /proposals/{id}`, `values`, `end`) also go without client headers, since a card has no client. To be checked when JulOS has the route.

## Where it shows

- In the chat: the card in the message flow, placed by the thread where the step of the tool stands (like the memory card). `SuggestionCard` is one component for the chat and the overview.
- In the morning and evening note: up to three cards inside the note's card on the overview.

## Tests (security and logic)

- Person B never sees, presses or changes A's card; an administrator neither.
- A press runs the stored values once; a second press does nothing.
- A dangerous tool never becomes a card; a tool the person may not use never becomes a card.
- A used card id, a stale press or a refusal runs nothing; a fallback to `waiting` runs only after the JulOS approval.

## Built state

- **Data:** migration `018_suggestions.sql`: `suggestions` (id, user_id, source_kind chat|note, source_id, source_message, app origin and name, tool, title ≤ 120, arguments jsonb, preview ≤ 500, state proposed|running|waiting|done|declined|failed, proposal, told_gone, result_code, created_at, updated_at). Every statement names the person (DATA-03); removed after 30 days (the hourly housekeeping of `DailyNoteWorker`).
- **Rules** (`SuggestionRules`, pure): the tool must be in the person's full open tool set under exactly this name, must not be read-only and must belong to an app; arguments a JSON object of at most 8 KB whose preview fits the card whole (`too_long` otherwise: the card never hides part of what the press runs); title cleaned (at most 120 characters, not empty); the preview is made from the arguments (`key: value` lines, at most 500 characters): **the app's own preview needs a call of the write, so it is not available at suggest time** (JulOS shows this preview). At most 3 per answer of the chat and per note.
- **The tool `suggest(tool, title, arguments)`** is offered in the chat when the provider can use tools and the person has at least one write tool. It asks the app about the danger (`DangerOfAsync`): `dangerous` means no card and an error to the model. It stores the card (state proposed) and a tool step that holds it (`source_message`), and tells the model nothing was done. The note offers ONLY `suggest` (the write tools of the person go into its description), reads its calls from the answer (at most 3, never another tool), validates against the person's full set; the note text stays as it was.
- **The press** (`RunSuggestion`, `/suggestions/{id}/run`, permission `ai.chat`): proposed to running in one conditional update (a second press, a decline, a stranger's press find nothing to take), danger from the app, the proposal as the card caller, then approved: statement, call once, end, state done or failed; waiting: state waiting with the proposal id. `DeclineSuggestion` (`/suggestions/{id}/no`) is proposed to declined. The browser sends no values.
- **Waiting cards** go through the `ApprovalWorker` every 15 s (`SuggestionApprovals`): the values JulOS hands back must equal the card's stored arguments (else nothing runs, JulOS is told `arguments_mismatch`, the card fails); the shared step class `ApprovedRun` (tell gone, state, take, values once, statement, call once, end) is used by the worker for agents, for cards and by the press. Denied at JulOS: declined; ended otherwise: failed. A card that was taken and never finished is failed with `unclear` after 20 minutes and never run again.
- **Caller:** `ToolClient` knows its kind (`agent` or `card`); `JulosStatements` has one code path for both (a card sends no client headers, no `outside`, no `chat`).
- **Not checked:** against the real JulOS (the route does not exist there yet); the look at 375 px and wide, light and dark, was left to the walkthrough of the chief; the app's own preview; a real provider that proposes a card.

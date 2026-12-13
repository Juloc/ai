# Suggestion cards: plan (step 4 of VISION.md)

The AI proposes a concrete step as a card ("Aufgabe anlegen: Zug buchen, morgen" with a button); the press is the confirmation (the owner's answer of 13 Dec: in the chat and in the morning note, the press creates it directly, no second JulOS approval). Plan only; nothing is built until the JulOS side below is agreed.

## What a card is

- Made from a write tool of a connected app that the person may use (first: To-Do `add_item`, Calendar `add_entry`), with the exact arguments, a short title and the app's own preview.
- The model never runs the write. In the chat it calls a built-in tool `suggest(tool, arguments)`, like `memory_propose`; in the morning note the note may carry at most three suggestions. Both store the card as data (`suggestions`: id, user_id, source chat or note, app, tool, arguments, preview, state proposed/done/declined/failed, created_at), every statement filtered by the person (DATA-03).
- The card shows the app, the title, the preview and two buttons: the action ("Anlegen") and "Nein". The press is a POST of the person's own session (SEC-04); what runs is what the card stored, never what the browser sends. Once only: proposed to done or failed in one conditional update.
- A dangerous tool (the app marks it `destructiveHint`) never becomes a card; it stays with the JulOS approval.

## The JulOS side (agreed in principle with the JulOS chief, 13 Dec; final contract pending)

- The press here is sent to JulOS as a proposal on this app's own connection (no agent client): `POST /api/tools/v1/proposals` with `kind: "card"` and `card: {id, confirmedAt}`. JulOS approves at once and signs a normal `approved` statement, so no app and no base contract changes.
- JulOS's own danger level decides: what JulOS treats as dangerous, over 30 card confirmations an hour per person, or with the person's switch off (JulOS settings, Personal, AI; on by default) falls back to a normal JulOS approval; the card then says it waits there.
- The card id is used once, `confirmedAt` is at most 60 seconds old; values are sealed and fingerprinted as today. JulOS's history shows "Bestätigt in der KI-App" (`tool.card`).
- Answers: `approved` (fetch the statement, call once, end), `waiting` (normal approval), `409 card_used`, `400 card_stale`, `403 not_permitted` (nothing runs).

## Where it shows

- In the chat: the card in the message flow (the base chat part's card slot, asked of the base chief; until it exists the card is this app's own component placed by the thread).
- In the morning note: up to three cards under the note on the overview.

## Tests (security and logic)

- Person B never sees, presses or changes A's card; an administrator neither.
- A press runs the stored values once; a second press does nothing.
- A dangerous tool never becomes a card; a tool the person may not use never becomes a card.
- A used card id, a stale press or a refusal runs nothing; a fallback to `waiting` runs only after the JulOS approval.

# Suggestion cards: plan (step 4 of VISION.md)

The AI proposes a concrete step as a card ("Aufgabe anlegen: Zug buchen, morgen" with a button); the press is the confirmation (the owner's answer of 13 Dec: in the chat and in the morning note, the press creates it directly, no second JulOS approval). Plan only; nothing is built until the JulOS side below is agreed.

## What a card is

- Made from a write tool of a connected app that the person may use (first: To-Do `add_item`, Calendar `add_entry`), with the exact arguments, a short title and the app's own preview.
- The model never runs the write. In the chat it calls a built-in tool `suggest(tool, arguments)`, like `memory_propose`; in the morning note the note may carry at most three suggestions. Both store the card as data (`suggestions`: id, user_id, source chat or note, app, tool, arguments, preview, state proposed/done/declined/failed, created_at), every statement filtered by the person (DATA-03).
- The card shows the app, the title, the preview and two buttons: the action ("Anlegen") and "Nein". The press is a POST of the person's own session (SEC-04); what runs is what the card stored, never what the browser sends. Once only: proposed to done or failed in one conditional update.
- A dangerous tool (the app marks it `destructiveHint`) never becomes a card; it stays with the JulOS approval.

## The JulOS side (to agree with the JulOS chief)

Today a write through the agents door is proposed to JulOS, the person allows it there, and JulOS seals the values. For a card the person has already confirmed in this app, in their own session, the exact values. What is needed: a way for this app to tell JulOS "this person confirmed exactly these values just now", so JulOS issues the approval without asking again. Open questions for JulOS: the shape (a proposal with `confirmedBy: "ai-card"` and the person's `sub`, allowed only for routine tools, only for this app's connection, logged as such), whether JulOS wants a step for the person to turn it on, and how the history shows it.

## Where it shows

- In the chat: the card in the message flow (the base chat part's card slot, asked of the base chief; until it exists the card is this app's own component placed by the thread).
- In the morning note: up to three cards under the note on the overview.

## Tests (security and logic)

- Person B never sees, presses or changes A's card; an administrator neither.
- A press runs the stored values once; a second press does nothing.
- A dangerous tool never becomes a card; a tool the person may not use never becomes a card.
- Without the JulOS agreement nothing runs (the card says it could not be done).

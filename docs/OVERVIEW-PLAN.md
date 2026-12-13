# Morning overview and evening look back: plan (step 3 of VISION.md)

The AI speaks up twice a day for each person who turned it on: a short overview in the morning and a look back in the evening. Plan only; the place on the page needs the owner's yes on pictures before release.

## What it says

- **Morning:** today's appointments (Calendar), the tasks due today or overdue (To-Do), the person's goals from memory (MEMORY-PLAN.md), and at most one sentence of advice. At most about 80 words.
- **Evening:** three sentences: what got done today, what is still open, what helps tomorrow (the owner's words of 12 Dec).

## How it runs

- A worker (`Workers/DailyNoteWorker.cs`) checks every minute which persons are due; each person has a morning and an evening time (defaults 07:00 and 20:00, their own time zone).
- It reads through the same tool paths as the chat (the agents door to JulOS, read tools of To-Do and Calendar only; never a write). When a tool is missing or not allowed, the note says so in one line and goes on.
- It asks the person's chosen provider for the note; memory lines go only when that provider is trusted (the owner's rule of 13 Dec).
- The note is saved per person (`daily_notes`: user_id, kind morning/evening, date, text, tokens); every read is filtered by the person (DATA-03). Kept 30 days.
- One notification each through the base's `Notifier` (SHELL-05): "Dein Morgenüberblick ist da" without any value in the push text. A tap opens the note.
- Costs go to the person's budget like a chat turn; when the budget is used up, no note is made and nothing is sent.

## Where it shows

- A card at the top of the overview page ("Heute" in the morning, "Dein Tag" in the evening), with the last note and a button "Im Chat weiterreden" that opens a new chat with the note as its first assistant message.
- Settings (personal): a switch "Morgen- und Abendnotiz", the two times, the provider.

## Tests (security and logic)

- Person B never reads A's notes; an administrator does not either.
- Due-time rule: a person is due once per day and kind, also across a restart, in their time zone.
- No push and no note when the switch is off or the budget is used up.
- Memory lines go only to a trusted provider; the push text holds no value.

## Open for the owner

See the coordinator message of 13 Dec; the answers go here.

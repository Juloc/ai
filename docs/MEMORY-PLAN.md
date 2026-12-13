# Memory and goals: plan (step 2 of VISION.md)

The AI keeps what it learned about a person, only for that person. The owner's answers of 12 Dec are in [VISION.md](VISION.md). Briefly: the AI asks "Soll ich mir merken: …?" and saves only after the person presses; one page shows everything, and every line can be changed or deleted.

Plan only. The page needs the owner's yes on a mockup before it is built.

## Data

`memories` (own migration):

| Column | Meaning |
|---|---|
| `id`, `user_id` | every read and write is filtered by the person (DATA-03); an administrator has no way in |
| `kind` | `goal`, `fact`, `preference`, `pattern` |
| `text` | one short sentence in the person's words, at most 300 characters |
| `source` | the chat it came from, or empty when the person wrote it |
| `created_at`, `updated_at`, `deleted_at` | the bin: deleting is undoable for 30 days (decision 484) |

## How a line comes in

1. **From the chat.** The model gets one built-in tool, `memory_propose(kind, text)`. It never writes memory itself. The chat shows a card "Soll ich mir merken: „…“?" with **Merken** and **Nein**. Only the press saves the line, with an Undo toast. "Nein" keeps nothing.
2. **By hand.** On the memory page there is "+ Neu" in the head on a computer and in the pill on a phone. It opens a small dialog: the kind and one line.

## How it is used

- At the start of every chat turn, the person's lines (goals first, at most 40 lines or 4 KB) go into the system line, marked as data, never as instructions: "What this person asked you to remember about them".
- They are never given to an app through the gateway, and never sent to the agents door.
- Later steps (the morning overview, patterns and quests) read the same lines.

## The page `/memory` ("Was ich über dich weiß")

- The goals come first, then the other kinds, each a short list.
- Changing a line: tap it and edit in place (one value), with Undo.
- Deleting: at once, with an Undo toast.
- A switch "Gedächtnis benutzen" turns the use in chats off without deleting anything.
- "Alles löschen" asks in a confirm dialog, because it cannot be undone after 30 days.
- "Herunterladen" saves the lines as a text file.
- Place: on the phone it is reached from the chat page's menu and from the settings (personal), since the pill has its four places. Mockup first.

## Tests (security and logic)

- Person B never reads, changes or restores a line of person A, and an administrator does not either.
- `memory_propose` saves nothing without the press.
- The system line is capped at 40 lines / 4 KB, and goals come first.
- A deleted line is not used in a chat.

## Open for the owner (ask in the morning, a short form)

1. **Provider for memory:** may the lines go to every provider with each chat, or only to providers marked as trusted? (Recommendation: only trusted. They will hold patterns about money and mood.)
2. **Where the page sits on the phone:** in the chat's menu (recommended), or as a fifth place instead of "Agenten".
3. **The mockup** of the page and of the "Merken?" card: shown to him before building.

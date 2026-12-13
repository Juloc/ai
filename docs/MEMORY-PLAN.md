# Memory and goals (step 2 of VISION.md)

Built (13 Dec, on `feature/memory`). The AI keeps what it learned about a person, only for that person. The owner's answers of 12 Dec are in [VISION.md](VISION.md). Briefly: the AI asks "Soll ich mir merken: ...?" and saves only after the person presses; one page shows everything, and every line can be changed or deleted. The look is the owner's mockup of 13 Dec (his yes); the same page and card are built from the kit.

## Data

Migration `016_memory.sql`:

| Table or column | Meaning |
|---|---|
| `memories.id`, `user_id` | every read and write is filtered by the person (DATA-03); no service takes a person's id, so an administrator has no way in |
| `kind` | `goal`, `fact`, `preference`, `pattern` |
| `text` | one short sentence in the person's words, 1 to 300 characters, blanks collapsed |
| `source`, `from_chat` | the chat it came from (null when the person wrote it, or the chat is gone: `from_chat` tells which); `source_message` is the card that was pressed |
| `previous_text` | the text before the last change, for the Undo of an edit |
| `created_at`, `updated_at`, `deleted_at` | the bin: deleting is undoable for 30 days (decision 484, `AddBinPurge("memories")`) |
| `memory_prefs.use_in_chats` | the person's switch "Gedächtnis benutzen" (no row: on) |
| `ai_providers.trusted` | the owner's mark "Vertraut (bekommt dein Gedächtnis)", off at the start |

Code: `MemoryRules` (pure: kinds, limits, the block of the system line), `MemoryStore` (what the chat engine reads), `Service/Memory/MemoryServices.cs` (one service per step, permission `ai.chat`), `Pages/Memory/` (the page and its steps), `Pages/Chat/ChatMemoryPages.cs` (the steps of the card).

## How a line comes in

1. **From the chat.** The model gets one built-in tool, `memory_propose(kind, text)`, when the person's memory is on and the provider can use tools. It never writes memory itself: the call is stored as a tool step in state `proposed` (the arguments, cleaned), and the chat shows the card "Soll ich mir merken: „...“?" with **Merken** and **Nein**. Only the press saves, and what is saved is what the step holds, never what the browser posts. "Merken" shows a toast "Gemerkt." with Undo (the line goes to the bin and the card asks again); "Nein" keeps nothing and the card is gone. A kept card is one quiet line. At most three proposals count in one answer.
2. **By hand.** On the memory page "Neu" (in the head on a computer, in the pill on a phone) opens a small dialog: the kind and one line.

## How it is used

- At the start of every chat turn, when the person's switch is on AND the provider of the turn is marked as trusted, the person's lines (goals first, then facts, preferences, patterns; within a kind the newest first; at most 40 lines and 4 KB, so when there are more, the oldest lines of the last kinds stay out) go into the system line, marked as data, never as instructions. For any other provider the lines are not even read.
- Only live lines count: a deleted line is not used. With the switch off nothing is read and the tool is not offered; nothing is deleted.
- They are never given to an app through the gateway, and never sent to the agents door (those paths do not build this system line).
- Later steps (the morning overview, patterns and quests) read the same lines.

## The trusted mark

A switch "Vertraut (bekommt dein Gedächtnis)" on the provider's setup dialog (`/providers/{id}`), off at the start. Turning it on loosens, so it is a step with a step-up (`EnableProviderTrust`); taking it away needs none (`SetProviderTrusted`). It is not the code rule `AiRules.IsTrusted` that keeps sensitive apps away from OpenRouter (see DECISIONS).

## The page `/memory` ("Was ich über dich weiß")

- A card per kind in order (goals, facts, preferences, patterns), each a short list; a line shows where it came from.
- Changing a line: the pencil leads to `/memory?edit={id}`, which shows that one line as a field with Save and Cancel (works without script); Undo in the toast.
- Deleting: at once, with an Undo toast (`/memory/{id}/delete`, `/memory/{id}/undo`).
- "Neu": the dialog `/memory/new`.
- The switch "Gedächtnis benutzen" turns the use in chats off without deleting anything (with script it sends itself when it moves).
- "Alles löschen" asks in a confirm dialog (`/memory/clear`), then every line goes to the bin at one moment; the toast has Undo for that moment.
- "Herunterladen": `GET /memory/download`, the lines as a text file (the one address of the memory that is no page; behind the session and `ai.chat`).
- Place: the chat menu (Umbenennen, Was ich über dich weiß, Löschen) and the personal part of the settings; the pill keeps its four places.

## Tests (security and logic) in `tests/Ai.Tests/MemoryTests.cs`

- Another person and an administrator never read, change, restore or delete a line, also not through the download or the page.
- `memory_propose` saves nothing without the press; only the owner of the chat can press; a second press saves nothing.
- The system line is capped at 40 lines / 4 KB, goals first, and a line cannot bring a line break into it.
- Deleted lines and the switch off are not used; an untrusted provider gets no line; the lines of one person never reach the chat of another; an app of the gateway never gets them.

## Not built

Patterns that the AI finds by itself (the tool exists for every kind, but the AI is only told to propose lasting things the person said), a search over the lines, and family members (the permission `ai.chat` is the only gate).

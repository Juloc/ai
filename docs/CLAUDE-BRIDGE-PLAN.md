# Plan: Claude by subscription, and choosing who may use what (2026-12-24)

The owner agreed on 2026-12-24 to a trial of the bridge in a throw-away container (B0) and to the principle of the pages; the look is still open (variants). The fixed container waits for his yes after B0.

## What is wanted

1. Claude as one more provider that uses a Claude subscription through the Claude Code program, next to ChatGPT (Codex), the Anthropic API and OpenRouter.
2. Per app: tick what it may use, instead of a text field.
3. The app chooses its favourite from what it may use, for each task, in its own settings too.
4. See how much every provider has left, and an order of what is used first.

Parts 2 to 4 do not need the bridge and help every provider. They can be built first.

## What the rules of Anthropic say (read on 2026-12-24)

Source: `code.claude.com/docs/en/legal-and-compliance` and the support pages 17154008 and 15036540.

- A subscription sign-in is meant for the ordinary use by the person who bought it. Requests of **other people** must not run through it. Who builds a product should use an API key.
- Signing in to the unchanged program with one's own subscription is allowed, also where a platform hosts it. The sign-in must run through Anthropic's own flow; nobody else may keep or pass on the token.
- **Not answered there:** a private server that hands the requests of one person's own apps to the program. It is a grey area, and Anthropic may act without notice. The owner decides knowing this.
- `claude -p` with a subscription counts on the same 5-hour and weekly limits as the person's own chats.
- The monthly API credit of some plans works only with an **API key** of the linked Console organization. It never pays for the bridge. The Anthropic provider that exists already uses it: nothing to build except showing it. When it is used up, calls stop, unless the organization has bought credit or automatic top-up: then that is charged.

So there are two ways to Claude, and they are different providers in the app: `anthropic` (API key, credit) and `claude` (subscription, the bridge).

## 1. The bridge

The pattern of the Codex container (`docs/CODEX-SIDECAR.md`): its own container, its own user, its own volume for the sign-in, one Unix socket, no data of the app, no published port, read-only, a self-test.

- **The program:** the official build, unchanged, one pinned version with its checksum, updates off, telemetry off. All of its sign-in methods stay as they are; no API key is ever set in the container.
- **One process per request:** `claude -p` with `--input-format stream-json --output-format stream-json --verbose --no-session-persistence --max-turns 1 --tools "" --strict-mcp-config --disallowedTools "mcp__*" --setting-sources ""`. Never `--bare` (it ignores the subscription, and is announced as the later default of `-p`: one more reason for the pinned version).
- **No free arguments over the socket:** the gate knows the commands `chat`, `login`, `login-status`, `logout`, `version`, `selftest`. The model is one of a fixed list (`opus`, `sonnet`, `haiku`: always the newest of the program), the effort one of a fixed list, the longest answer a number. The system text goes into a file in the memory folder of the container, never on the command line, and is removed after the call.
- **Fail closed:** the first message of the program names its tools, its MCP servers and how it is signed in. Any tool, any server or an API key: the process is killed and the call refused.
- **Sign-in:** the page shows Anthropic's address; the person signs in there and types the code it gives into the page, which passes it to the program and keeps nothing. The token stays in the container's volume. The page says when the sign-in ends.
- **Images:** when the trial (B0) shows that they work. PDFs, tools and pictures: no.

### Only the one who signed in

The gateway cannot know who stands behind an app's call: `X-AI-Person` is a random word of each app. So the provider is **personal**:

- The person who signs in owns it. In the chat of this app only that person sees and uses it, also for the daily note.
- An app may use it only with the mark "Nur ich benutze diese App", set by the owner of the sign-in. It is off, and a new app never has it.
- In an app with the mark every call must carry a person, and always the same one: the first is kept, a second is refused (`provider_personal`). Taking the mark away forgets it.
- It is never a default, never an automatic suggestion and never a fallback for an app without the mark. Agents (`/mcp`) do not get it.

### The reserve

The rule of `CodexReserve` for every plan provider, each with its own percentage: above it the apps get `plan_limit` and go to the next model of their order. For Claude the start value is 50 percent, because the same limit carries the owner's chats. Without a reading nothing is known: then the bridge serves no app (stricter than Codex, on purpose).

## 2. What an app may use: ticking

The text field "Erlaubte Anbieter und Modelle" becomes a list: one row per connected provider with a switch, below it "alle Modelle" or a choice of some. It writes the same list as today (`provider` or `provider/model`), so nothing changes for the apps. A provider that is not connected is not in the list; an entry for one stays and is named.

## 3. Order and room

Per app, instead of the single fallback model:

- **Reihenfolge:** up to five models. The first with room is used; at a limit the next one.
- **Or "Was am meisten frei ist":** among the plan providers of the order the one with the largest share left (of the window that is fuller). A provider that is paid by use comes only when no plan has room.
- Only models in the order are ever used. So a call costs money only when the owner has put a paid model there; the notice that a paid model stepped in stays.
- The existing fallback becomes place two of the order (migration).

What is left, for each provider:

| Provider | What can be shown |
|---|---|
| Claude (Abo), ChatGPT | percent used and the time of the reset, for the 5 hours and the week, from the program |
| OpenRouter | the credit of the key, from its own call |
| Anthropic, OpenAI (key) | no reading with a normal key: the tokens and the estimated price of this app's own calls this month, against an amount the owner types in; marked as estimated |

## 4. The app chooses

The model per task exists on branch `feature/app-media-page` (the administrator chooses in this app). Added:

- `GET /api/ai/v1/purposes`: the tasks of the calling app, for each the models it may use, with names and room, and the choice now.
- `PUT /api/ai/v1/purposes/{key}/model`: the app sets the choice, only from what it may use. "Automatisch" means the order. One store: both pages show the same choice.
- In base: the two calls in `HubAi` and one ready card "Modell je Aufgabe" for the settings of every app, so no app builds its own. For the base chief to judge.

### How a call finds its model (contract for A2)

1. A model chosen for the task (`purpose`) goes first. "Automatisch" is no choice.
2. Then the order of the app. With an order the model the app names in the call no longer counts; without one everything stays as before (the named model, then the default).
3. "Was am meisten frei ist" sorts the order anew for each call: plan providers by the share left in their fuller window (no reading: after those with one), then free models, then paid ones, each group in the owner's order.
4. A model is passed over when it is not allowed now, its provider is off, not verified, not signed in or at its limit (also the reserve), or it cannot take what the message carries. Each is tried once, and only before the first piece of the answer. Any other error is the answer, as today.
5. Nothing left: the refusal of the first one that was tried.
6. `fallback` in the answer, the mark in the usage and the notice for a paid model stay as they are and mean "not the first of the list".

## Slices

| | What | Needs |
|---|---|---|
| A1 | release what an app may use (built as the page's presets and fold "Freigegeben", without the Claude subscription) | the owner's yes to the page |
| A2 | order, "most room", what is left per provider (built: server and the app's page) | the same |
| A3 | the app chooses (two calls, base part, Novel Studio) | base chief, the same |
| B0 | trial by hand in a throw-away container: sign-in, no tools, the limits (`rate_limit_event`, `/usage`), images, memory, time per call | the owner's yes and his own sign-in |
| B1 | container, gate, self-test | B0 good, the owner's yes to the container |
| B2 | provider, personal mark, reserve | B1 |
| B3 | page of the provider | the owner's yes to the page |

If B0 shows that the limits cannot be read, the bridge stops there and goes back to the owner.

## What the trial showed (B0, 2026-12-24)

Six short calls in the throw-away container with the owner's own sign-in, the arguments of section 1:

- Haiku, Sonnet and Opus answered, in their newest versions; a picture through the input stream works.
- The first message named no tool, no MCP server and no API key every time. Asked for a file and a command, the model had nothing to do it with. The program also names built-in plugins and agent kinds: the gate allows only plugins whose path is `builtin`.
- What is left can be read: every answer brings a `rate_limit_event` with the share used of the week and its reset, and `/usage` with `-p` says the same as text without asking a model (no tokens, under a second). No 5-hour window was named in either, so the reader must take whatever windows come.
- The event also says whether use beyond the plan may be charged (`overageStatus`). The gate serves no app when it may be.
- The first word came after 1.5 to 2 seconds, 4 on the first call. One call after the other: at most 352 MB.
- The start value of the reserve (50 percent) is low next to normal use of the own chats; the owner is asked about 80.

Not tried: a long text, several calls at once, a used-up plan, the server.

## Not known yet

- How long texts, several calls at once and a used-up plan behave.
- Whether the program names a 5-hour window when that one is the fuller.

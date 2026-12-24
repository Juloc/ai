# Plan: pictures, speech, one model per task, large jobs (2026-12-22)

Asked for by Novel Studio (chapters become audio plays and voiced visual novels), useful for every app. Rule AI-01: an app asks the AI only through `HubAi` of the base, and `HubAi` asks this gateway.
The owner's rule for it: best quality, no extra costs. Free models first; a paid one only after an admin switched it on.

## What belongs where

| Part | `ai` | base (`HubAi`) |
|---|---|---|
| Speech | the way `/speech`, the provider, limits, booking, pages | `SpeakAsync` |
| Pictures | the way `/images`, the Codex bridge, limits, booking, pages | `DrawAsync` |
| One model per task | the choice of the admin, kept per app and task | sends the purpose, names the app's purposes once at the start |
| Large jobs | nothing new: the budgets here stay the hard limit | an order with its own number of calls |

The base part is agreed with the coordinator, who reviews and merges base (2026-12-22): purposes are opt-in, an order runs on the base's own job queue, `ai.order_calls` starts at 0, and this chat builds it on a branch of base.

## 1. Speech: `POST /api/ai/v1/speech`

OpenRouter, `POST /api/v1/audio/speech`; the models from `/api/v1/audio/speech/models` (looked up 2026-12-22: 52 models, 3 free). Read in its contract, not tried with a real key:

| Free model | Formats | Voice from a clip | Mood in words | Speed |
|---|---|---|---|---|
| `fish-audio/s3-pro:free` | mp3, pcm | 1 clip | yes | 0.5 to 2 |
| `fish-audio/s2.1-pro-free:free` | mp3, pcm | 1 clip | yes | 0.5 to 2 |
| `heygen/heygen-voice-1-turbo:free` | pcm | 1 clip (the page also speaks of an own HeyGen key) | no | no |

**Request:** `{"model":"openrouter/fish-audio/s3-pro:free","text":"…","voice":"…","instructions":"…","speed":1.0,"format":"mp3","reference":{"mediaType":"audio/wav","data":"<base64>","text":"what is said in it"}}`. Only `model` and `text` are needed.
**Answer:** the sound itself (`audio/…`), whole, never in pieces: a failure is always a normal error of the contract. Headers `X-AI-Request`, `X-AI-Model`, `X-AI-Budget-Warning`.
**Models:** `GET /models?kind=speech` (format, voices, clip, free). `GET /models` alone stays as it is, so apps of today see nothing new.

- Text at most 4000 characters, one clip of at most 4 MiB (wav, mp3), sound at most 16 MiB, 5 minutes.
- A clip needs `files allowed` for the app, like a picture. A clip is a voice of a person: never stored, never logged.
- Free means the id ends in `:free` (and no price above 0, should the list name one); everything else is refused (`403 paid_not_allowed`) until an admin switches paid voices on.
- OpenRouter is not trusted, so a `sensitive` app gets no speech.

**Limit of the free models, important for a volume:** OpenRouter allows 20 free calls a minute and **50 a day**; 1000 a day once an account has bought 10 dollars of credit in total. All free models share it, the labels too. A volume spoken sentence by sentence does not fit into 50 a day.

## 2. Pictures: `POST /api/ai/v1/images`

By Codex within the ChatGPT plan. Read from the protocol of the pinned version 0.171.0 (`app-server generate-json-schema`):

- A picture comes back as an item `imageGeneration` with the picture itself as Base64 in `result`. No file has to be read out of the container.
- A message takes pictures as a data address (`{"type":"image","url":"data:…"}`), so a reference picture needs no file either. The models of the plan name `image` as input.
- **Proven on 2026-12-22 with the real program: yes.** Two pictures over the gate, read-only, without approvals, every other tool off: a figure, then the same figure from the first picture as a reference, running and shouting. Face, hair, clothes, bag and lantern stayed the same.
- **One more switch is needed.** The models of today call their tools only through a script helper (`code_mode_host`), which the bridge switches off; with `image_generation` alone the model says the tool is not there. `features.code_mode.direct_only_tool_namespaces = ["image_gen"]` offers the picture tool directly and the helper stays off.
- **Time:** 47 and 61 seconds. **Size:** the program decides (1024 x 1536 and 1199 x 1312), about 1.5 to 2 MB as PNG; a wish goes into the text.
- **Cost:** the window of 5 hours rose by about 1 % per picture (2 % for both, whole numbers only), the week by less than 1 % for both. So the week's share is not known yet; the first larger order measures it.
- **A copy stays** in the container (`generated_images` in its home). It has to be removed after every picture.
- **The model can name a file** of the container as a reference (`referenced_image_paths`). The finished item lists such files (`inputImages`); a picture made from one is refused.

The way: `{"model":"codex/...","prompt":"...","references":[{"mediaType","data"}]}`, at most 4 references, one picture per call, answer `image/png` with the headers of speech.
In the bridge only a picture call switches `image_generation` on, and only there an item `imageGeneration` is allowed; every other tool still ends the call, a text call stays exactly as it is. The gate gets one fixed command that empties the folder of the copies.
The reserve of the owner holds for pictures as for text.

**As built (S3 b):** the contract stands in [GATEWAY.md](GATEWAY.md), "Pictures". `prompt` at most 8000 characters, references at most 8 MiB together and only for apps that may send files. The answer has the media type of the picture (png, jpeg or webp). `GET /models?kind=image` lists the models of the providers that can draw.

## 3. One model per task

An app names a purpose with every call (`"purpose":"novel.labels"`); `HubAi` has the word already and only logs it today.

- At its start the app tells its purposes once: `PUT /api/ai/v1/purposes` `[{"key":"novel.labels","kind":"text","name":{"de":"…","en":"…"}}]`, at most 20, kinds `text`, `speech`, `image`. They then stand on the app's page here before the first call.
- The admin picks a model per purpose from the models the app may use. Nothing picked: the default as today. The effort is **not** chosen per task: the owner's approved page has only the model.
- Order: the choice for the purpose, then the model the call names, then the default. An app that sends no purpose sees no change.
- A choice widens nothing: the allowed list, `sensitive`, limits and the paid switch are checked after it.

## 4. Large jobs

Today `HubAi` allows 100 calls per person and day and 60 seconds per call. These numbers protect against a mistake in a page, not against cost: cost is limited here, in tokens. So the numbers stay, and a volume gets a way of its own.

**An order** (base): `StartOrderAsync(person, purpose, calls, estimate)`.
1. The app shows what it expects (calls, tokens, characters, pictures); the person starts it with a button.
2. The order has its own number of calls and an end (7 days). Its calls count against the order, not against the 100 of the day.
3. An admin sets the largest order (`ai.order_calls`, **0 = off, the start**) and how many run at a time (1 per person).
4. A call of an order may take 5 minutes (the limit here). Every call is a job of the base's queue (`Jobs`, decision 739 there), with the order and the number as its key: no second worker, a restart loses nothing, never while a page waits.
5. **Every budget here still counts every call:** app per day and month, person per day and month, the owner's reserve. When one is used up the rest of the order is queued for after `resetsAt` and goes on by itself; it can be stopped at any time.
6. The app keeps every result under its number, so nothing is made twice.

Here nothing changes for it: 2 calls at the same time and the rate per minute stay. The base's queue runs one job at a time, so 300 calls of 10 seconds take about 50 minutes, and other jobs of the app wait their turn between them.

## 5. Budgets and pages

Tokens do not fit a voice or a picture, so each has its own number and is never converted: speech in **characters**, pictures in **pieces**.

- Per app: a limit per month, and one per day if wanted. **No limit means not allowed** (other than with tokens), so no app of today gets anything new.
- Per person: counted from the start, with limits across all apps like for tokens.
- Calls that run at the same time reserve first, as with tokens. 80 % warns, 100 % refuses (`budget_exceeded`).
- The usage page, the app page, the models page and the providers page (switch for paid voices) show it. **Each changed page goes to the owner as a picture before it is built.**

## Slices

| | What | Where | Waits for |
|---|---|---|---|
| S1 | Speech: provider, way, limits per app (set on the app page), counting, tests: **built**, not tried with a real key | `ai` | - |
| S2 | Proof of the pictures: **done, yes** | - | - |
| S3 | Pictures: a) the bridge and the gate: **built**, b) the way, limits (set on the app page), tests: **built**, tested with the fake provider, the way as a whole not tried with the real program | `ai` | - |
| S4 | Pages: limits of an app (**built**: the app page, card "Bilder und Stimmen"), usage, models, paid switch | `ai` | the owner's yes to the pictures of the pages |
| S5 | One model per task: purposes, choice, page: **built** (migration 030; tested with the fake provider; no app sends purposes yet) | `ai` | - |
| S6 | `SpeakAsync`, `DrawAsync`, purposes, orders | base | the base chief; the owner for new settings |
| S7 | Limits per person for speech and pictures | `ai` | S4 |

Speech and pictures are off for every app until an admin sets a month limit on its page; paid voices stay off until the switch of S4 exists.

## Open for the owner, with S4 and S6

- Whether an app that is newly connected gets a small limit for the free voices by itself (a hand step at the setup counts as a fault, but the text leaves the house). Proposal: the app asks for it when it connects, and the page of the consent says so.
- The start value of `ai.order_calls`. Proposal: 500, once the first volume was tried with a small order.

# The gateway: the contract for apps

The contract of the `ai` app for the other apps of the family. It is **the contract of the JulOS gateway, unchanged** (shapes, error codes, headers, booking rules), so the base's AI client changes only its address. Ported from JulOS `docs/AI-GATEWAY.md`; this page is the one that counts for `ai`. Error `message` texts are German (for a person reading a log): a program reads `code`.

Where it lives: `src/Ai/Service/Gateway/GatewayRoutes.cs` (the ways), `Logic/Gateway/GatewayAccess.cs` (key, lock, scope, rate), `Service/Gateway/GatewayServices.cs` (models, usage, chat), `SpeechServices.cs` (speech) and `ImageServices.cs` (pictures; what speech and pictures share is `UnitCalls.cs`), tests in `tests/Ai.Tests/AiGatewayTests.cs`, `SpeechTests.cs` and `ImageTests.cs`.

## The API for apps

Base: `https://<this app>/api/ai/v1`. Every call carries `Authorization: Bearer <key of the app>`. No cookie, no session, no other header needed.

| Call | Meaning |
|---|---|
| `GET /models` | the models this app may use: `{"models":[{"id":"openai/gpt-4.1","provider":"openai","name":"…","efforts":["low","medium","high"],"default":false}],"default":"codex/gpt-5.5","unavailable":[]}` |
| `POST /chat` | one request, answered as a whole or as a stream |
| `GET /purposes`, `PUT /purposes/{key}/model` | the app's own tasks and the model for each ([The app chooses](#the-app-chooses)) |
| `POST /speech` | a text as sound ([Speech](#speech)) |
| `GET /models?kind=speech` | the speech models this app may use ([Speech](#speech)) |
| `POST /images` | one picture from a text ([Pictures](#pictures)) |
| `GET /models?kind=image` | the models this app may order pictures from ([Pictures](#pictures)) |
| `GET /usage` | own usage and budget: `{"app":"Notes","budget":{"day":{"used":1200,"limit":200000},"month":{…}},"ratePerMinute":30,"recent":[…7 days…]}` |

**Request** (`POST /chat`):

```bash
curl -sN https://julos.example/api/ai/v1/chat \
  -H "Authorization: Bearer $AI_KEY" -H "Content-Type: application/json" \
  -d '{"model":"default","messages":[{"role":"system","content":"Answer briefly."},{"role":"user","content":"Hello"}],"effort":"low","maxTokens":512,"stream":true}'
```

| Field | Meaning |
|---|---|
| `model` | `provider/model` (for example `openai/gpt-4.1`) or `default`, the default model chosen in Settings |
| `messages` | `system`, `user`, `assistant`; `content` is a text, or a list of parts `{"type":"text","text":"…"}` and `{"type":"image","mediaType":"image/png","data":"<base64>"}` (images only for apps that may send them; the Codex bridge takes no images) |
| `effort` | optional, `minimal`, `low`, `medium`, `high`, `xhigh`; used where the model knows it, otherwise ignored |
| `maxTokens` | optional, 1 to 16384, default 1024 (not enforced by the Codex bridge, which has no such option) |
| `stream` | `false` (default): one JSON answer; `true`: Server-Sent Events |

**Optional header** `X-AI-Person: <label>` on `/chat`: a random id per person of the app (22 to 64 characters of `A-Z a-z 0-9 _ -`), so the owner can count and limit tokens per person across apps. Never a name, a mail address or a token. See "As built" below for what is stored and shown.

**Answer as JSON:** `{"id":"req_…","model":"openai/gpt-4.1","text":"Hi!","usage":{"inputTokens":9,"outputTokens":2},"budget":{…},"warning":"day"}` (`warning` only at 80 % of a budget).

**Answer as a stream** (`text/event-stream`): `event: start` (`id`, `model`), then any number of `event: text` (`{"text":"piece"}`), then `event: done` (`usage`, `budget`, `warning`). A failure after the first piece is sent as `event: error` with the same body as an error; a failure before it is a normal HTTP error. Closing the connection aborts the call at the provider.

**Errors** are `{"error":{"code":"…","message":"…","scope":"day","resetsAt":"…"}}`:

| HTTP | `code` | Meaning |
|---|---|---|
| 401 | `missing_key`, `invalid_key` | no key, wrong key |
| 403 | `app_disabled`, `scope_missing`, `model_not_allowed`, `files_not_allowed` | the app is blocked, its key has no `ai` scope (all three routes), it may not use this model, it may not send images |
| 403 | `paid_not_allowed` | the owner allows only free models at OpenRouter ("Nur Gratis-Modelle") and this one costs money; `GET /models` does not list it, for every app and also as `default` or fallback; refused before the provider is called |
| 400 | `bad_person`, `bad_request`, `no_default_model`, `unknown_model` | `X-AI-Person` is present but not 22 to 64 characters of `A-Z a-z 0-9 _ -`; the body is wrong; `default` asked but none is set; the provider does not list this model (the list of `GET /models`, kept for a minute) |
| 413 | `request_too_large` | more than 320 KiB (12 MiB for apps that may send images), more than 256 KiB of text, more than 100 messages |
| 429 | `rate_limited`, `too_many_requests`, `budget_exceeded`, `plan_limit` | too many requests per minute (or too many wrong or missing keys from one address (a right key still passes), `Retry-After` is set), more than 2 at the same time, the day or month budget of the app is used up (`scope` `day` or `month`) or the limit per person (`scope` `person_day` or `person_month`), with `resetsAt`, the limit at the provider is reached |
| 502, 503, 504 | `provider_error`, `provider_unavailable`, `provider_not_ready`, `provider_off`, `provider_unverified`, `ai_disabled`, `timeout` | the provider failed, is not reachable, is not signed in or not turned on, the Codex bridge is not yet released by the owner, AI is off, the call took longer than 5 minutes |

**Budget.** Tokens in plus out, counted per UTC day and UTC month. At 80 % a response carries a warning (the header `X-AI-Budget-Warning: day|month` before the call, `warning` in the answer); at 100 % the call is refused with `budget_exceeded` before the provider is called. The admins of the instance get ONE notice through the bell when an app crosses 80 % of its monthly limit and ONE when it reaches 100 %, per app and month (`LimitNotices`; what was sent is kept in the table `admin_notices`, so a restart does not repeat it; a new month tells again). Calls that run at the same time count too: before the provider is called a call reserves its estimate (input estimate plus `maxTokens`) with the app and with the person label, and the check counts what is booked plus what the other running calls hold (check and reservation are one step, in process, released after the booking whatever way the call ends). So a single call may still overshoot a budget by its own size, but parallel calls no longer overshoot it together. What is booked per call is the **larger of what the provider reports and the gateway's own estimate** (four characters per token, 1000 per image), for input and output separately: a missing report, a report of 0 and 0 or a renamed field cannot make a call free. An abort or a timeout (the gateway's own 5 minutes or a provider `timeout`) without a reported output books at least `maxTokens` as output (a thinking model also computes without visible text). `GET /models` and `GET /usage` count against the same rate limit as `/chat`.

**What an app has to enter:** the address of the gateway (`https://<this app>/api/ai/v1`) and its key. Nothing else. An app that is used without the gateway can keep a bridge of its own; the one the gateway client for the base ([BASE.md](BASE.md)) takes the address and the key as its only settings.

**As built (2026-11-30; on its own branch, not released).** Decided by the owner on 2026-11-30, built as follows. Without the new header and with the existing keys nothing changes.

1. **One key per app, with scopes.** Each app has one entry and one key at the gateway (Settings, *KI*, section *Apps am Hub*: the one place to see an app, change its scopes, block it, renew its key, delete it). The owner ticks what the key may do: `ai` (the calls under `/api/ai/v1`), `notify` and `bindings` (both can be stored but have no route yet; the settings say so: *kommt später*). Migration `034` gives every existing app `ai`; the column has at least one scope and only these three values (a table check). The gateway checks the scope right after the key is verified (and after `app_disabled`), **before** AI-off, rate limit, parsing and every provider call, on all three routes: a key without `ai` gets `403 scope_missing` (`scope: "ai"` names the missing scope). The admin API (`POST /api/ai/apps`, `PUT /api/ai/apps/{id}`) takes `scopes` (a list of `ai`, `notify`, `bindings`; unknown or empty is `400 bad_scopes`); when it is left out a new app gets `["ai"]` and an edit keeps what the app has. Saving an entry on the app page keeps the scopes the page does not offer (`notify`, `bindings`); only the system door sets all three. The MCP agent keys are a separate thing and are not merged into this.
2. **Counting and limits per person, across apps.** `POST /chat` takes an optional header `X-AI-Person: <label>`: a stable id per person chosen by the app, never a name, a mail address or a sign-in token. Apps on base 2.0 send it by default: for a person who signs in through JulOS it is derived from their JulOS id (`j_` and 30 characters of a SHA-256, base decision 393), so the same person has the same label in every app and the limits per person really span all apps; a person without JulOS keeps a random label per app. Shape: 22 to 64 characters of `A-Z a-z 0-9 _ -`; present but invalid (too short or long, another character, empty, given twice) is refused with `400 bad_person` before the body is read and before the provider. The label is stored **only** as the key of a counter (table `ai_usage_person`: day, label, app, provider, model, requests, tokens in and out; deleted with the app and after 400 days), never in the log, the audit trail, an error text, and never sent to the provider. Only `/chat` takes the header; `/usage` and `/models` ignore it. Settings, *KI*, section *Je Person*: tokens per person and day and per month **across all apps** (0 or empty: no limit; day and month in UTC) and a table of usage per label (the first 8 characters only, with today, this month and total; the server never sends more). Over a limit: `429 budget_exceeded` with `scope` `person_day` or `person_month` and `resetsAt`, checked before the provider, after the budget of the app. At 80 % the same warning as for the budget of an app: header `X-AI-Budget-Warning` and field `warning` carry `person_day` or `person_month` (the budget of the app comes first when both would warn). Without the header, or without a limit, there is no extra query.

## Speech

An addition of this app (not part of the JulOS contract). Read in OpenRouter's contract, **not tried against the real OpenRouter**. The limits of an app are set on its page ("Pictures and voices"); no page sets the paid switch yet.

```json
{"model":"openrouter/fish-audio/s3-pro:free","text":"Hello","voice":"…","instructions":"calm","speed":1.0,"format":"mp3","reference":{"mediaType":"audio/wav","data":"<base64>","text":"what is said in it"}}
```

| Field | Meaning |
|---|---|
| `model` | `provider/model`; required unless a choice for the `purpose` gives one: there is no default model |
| `text` | required, 1 to 4000 characters |
| `voice` | optional, a name the model takes (at most 200 characters) |
| `instructions` | optional, the mood in words, at most 1000 characters |
| `speed` | optional, inside the range of the model |
| `format` | `mp3` or `pcm`; left out: `mp3` when the model has it, else `pcm` |
| `reference` | optional, a voice to copy: `audio/wav` or `audio/mpeg`, at most 4 MiB, `text` at most 1000 characters. Only for apps that may send files. Some models refuse a `voice` and a `reference` together (HeyGen): send one of them |

**Answer:** the sound itself (`audio/…`), whole, never streamed, at most 16 MiB; headers `X-AI-Request`, `X-AI-Model` and, at 80 % of a limit or above, `X-AI-Budget-Warning: day|month`. A failure is a normal error of the contract. One try at the provider, no fallback model, at most 5 minutes.

**Models:** `GET /models?kind=speech` answers `{"models":[{"id","provider","name","free","formats","voices","clip","instructions","speed":{"min","max"}}],"unavailable":[]}`. `voices` is left out when the model takes no voice and empty when it takes any name; `speed` is left out when it cannot be set. A `kind` other than `speech` or `image` is `400`; without `kind` the list of chat models is as before.

**Errors** besides those above (`bad_person`, `request_too_large`, `ai_disabled`, `rate_limited`, `too_many_requests` with the two places shared with chat):

| HTTP | `code` | Meaning |
|---|---|---|
| 403 | `speech_not_allowed` | the app has no month limit for speech |
| 403 | `model_not_allowed` | as for chat; a `sensitive` app gets no provider that is not trusted, so no OpenRouter |
| 403 | `paid_not_allowed` | the model is not free (the id does not end in `:free`, or the list names a price above 0) and paid voices are off |
| 403 | `files_not_allowed` | a `reference` from an app that may not send files |
| 400 | `unsupported_input` | the model does not take this format, voice, instructions, speed or clip |
| 429 | `budget_exceeded` | the text would pass the day or month limit (`scope`, `resetsAt`) |

**Limits** are in characters (of the text), per app, per UTC day and month, never converted into tokens. A month limit is what allows speech; a day limit is optional and at most the month. The characters are known before the call, so a call that would go over a limit is refused, and running calls hold theirs, so calls at the same time cannot pass it together. **Booked:** the characters of the text after success, an abort, a timeout, or an accepted call whose answer was unusable; a clear refusal by the provider is booked as a failed request with 0 characters. `GET /usage` does not show characters yet; a speech request counts there as a request with 0 tokens. Per person the characters are counted (`X-AI-Person`), without a limit yet.

Who may change what: the app page saves both kinds of limits with `SetAppMedia` / `WidenAppMedia` and the tool `set_app_speech` (`SetAppSpeech`) only lowers (first allowing, a higher or removed limit need the proof) and `SetPaidSpeech` / `WidenPaidSpeech` (switching paid voices on needs the proof), all `ai.write` and in the history. Saving an app's form and the system door leave the speech limits as they are.

**Privacy:** the text, instructions, voice and clip go to the provider (OpenRouter forwards them to third parties) and are neither stored nor logged here; a clip is the voice of a person. Only counts are stored.

## Pictures

An addition of this app (not part of the JulOS contract). One picture per call, made by the Codex bridge within the ChatGPT plan; the bridge's picture call was tried once with the real program (docs/MEDIA-PLAN.md), **this way as a whole not**. The limits of an app are set on its page ("Pictures and voices"); without a month limit pictures are off.

```json
{"model":"codex/<model>","prompt":"a red fox in the snow","references":[{"mediaType":"image/png","data":"<base64>"}]}
```

| Field | Meaning |
|---|---|
| `model` | optional, `provider/model` of a provider that can draw; left out or `default`: the first model this app may use (`400 no_default_model` when there is none) |
| `prompt` | required, 1 to 8000 characters, not only blanks. A wish for the size goes into the text |
| `references` | optional, at most 4 pictures to follow: `image/png`, `image/jpeg` or `image/webp`, at most 8 MiB decoded together. Only for apps that may send files |

**Answer:** the picture itself, whole (`image/png`, `image/jpeg` or `image/webp`, read from its first bytes, at most 20 MiB), with `X-Content-Type-Options: nosniff`, `X-AI-Request`, `X-AI-Model` and, at 80 % of a limit or above, `X-AI-Budget-Warning: day|month`. A failure is a normal error of the contract. One try at the provider, no fallback model, at most 5 minutes (a picture took 47 to 61 seconds in the proof).

**Models:** `GET /models?kind=image` answers `{"models":[{"id","provider","name"}],"unavailable":[]}`: the models of the providers that can draw, filtered like the speech models. The reserve of the owner does not change the list.

**Errors** besides those above (`bad_person`, `ai_disabled`, `rate_limited`, `too_many_requests` with the two places shared with chat and speech):

| HTTP | `code` | Meaning |
|---|---|---|
| 403 | `image_not_allowed` | the app has no month limit for pictures |
| 403 | `model_not_allowed` | as for chat; a `sensitive` app gets no provider that is not trusted |
| 403 | `files_not_allowed` | `references` from an app that may not send files |
| 413 | `request_too_large` | the references are more than 8 MiB together, or the body is over the limit of chat (320 KiB, 12 MiB with files) |
| 503 | `provider_unverified`, `provider_off` | as for chat |
| 400 | `unknown_model` | the provider cannot draw or does not list the model |
| 429 | `plan_limit` | the owner's reserve of the Codex plan (with `resetsAt`, before the bridge is called), or the limit at the provider |
| 429 | `budget_exceeded` | the day or month limit is used up (`scope`, `resetsAt`) |

**Limits** are in pieces (one call is one), per app, per UTC day and month, never converted into tokens or characters. A month limit is what allows pictures; a day limit is optional and at most the month. Running calls hold their piece, so calls at the same time cannot pass a limit together. **Booked:** 1 piece after success, an abort, a timeout, or an accepted call whose answer was unusable; 0 after a clear refusal (a failed request). The Codex bridge does not mark a picture that arrived and was then refused by the bridge as accepted, so that one books 0. The tokens a provider names for a picture are not booked. `GET /usage` does not show pieces yet; a picture request counts there as a request with 0 tokens. Per person the pieces are counted (`X-AI-Person`), without a limit yet.

Who may change what: the app page saves with `SetAppMedia` / `WidenAppMedia` and the tool `set_app_images` (`SetAppImages`) only lowers (first allowing, a higher or removed limit need the proof), all `ai.write` and in the history. Saving an app's form and the system door leave the picture limits as they are.

**Privacy:** the prompt and the references go to OpenAI within the ChatGPT plan and are neither stored nor logged here; a copy of a made picture stays in the Codex container for up to about an hour. Only counts are stored.

## Purposes

An addition of this app (not part of the JulOS contract): one model per task. An app tells its tasks once, at its start; the administrator may then choose a model for each on the app's page (the task's card under "Wer macht was"; the tool `set_app_models` does the same).

`PUT /api/ai/v1/purposes` with the app's key, body the whole list:

```json
[{"key":"novel.labels","kind":"text","name":{"de":"Wer spricht welchen Satz","en":"Who speaks which line"}}]
```

0 to 20 entries; `key` is `^[a-z][a-z0-9._-]{0,39}$` and stands once; `kind` is `text`, `speech` or `image`; `name.de` and `name.en` have 1 to 60 characters without control characters. Anything wrong is `400 bad_request` and nothing changes. Body at most 16 KiB (`413`). The same access as the POST calls (key, scope `ai`, rate per minute, AI on). Answer `204`.

The list replaces what the app reported before. A task that is no longer reported is deleted when it has no chosen model, else it is kept unlisted (not shown, not applied), so the choice survives an old version of the app. A changed `kind` clears the choice. Sending the same list again writes nothing.

## The app chooses

An app reads and sets the model of its own tasks; the app page shows the same choice (one store).

`GET /api/ai/v1/purposes`:

```json
{"tasks":[{"key":"novel.labels","kind":"text","name":{"de":"Wer spricht","en":"Who speaks"},"model":null,
  "models":[{"id":"codex/gpt-5.5","name":"GPT-5.5","provider":"codex","free":false,"left":62}]}]}
```

Only listed tasks of the calling app. `model` is the choice now, `null`: automatic (the app's order, else the model of the call). `models` are the ones the app may use now for that kind (the rules of `GET /models`, a `sensitive` app gets no provider that is not trusted, paid voices only while switched on; for text of an app with an order only the models of the order, and a stored choice outside it is told as `null`). `free`: the model costs nothing per call. `left`: percent left at its provider ([What is left](#what-is-left)), `null` when nothing can be named; for Codex it is what is left until the reserve stops apps. Prices are only asked when an amount is typed for that provider. The call waits at most 2 seconds for them and for the OpenRouter key (else `null`; the read goes on and is kept); more than one provider is asked at the same time. The access of the other `GET` calls (rate per minute, AI on).

`PUT /api/ai/v1/purposes/{key}/model` with `{"model":"provider/model"}` or `{"model":null}`, answer `204`. The access of the `POST` calls. `404 unknown_purpose` (not a listed task of this app), `403 model_not_allowed` (not among its `models`), `503 provider_unavailable` (its provider does not answer), `400 bad_request` (`model` left out or not a text). A change is in the history under `app:<name>`; the same choice again writes nothing.

## How a call finds its model

1. The model chosen for the task (`purpose`) goes first. **With an order, the order is what is released for text:** a choice that is not in it is skipped, as if automatic (also one stored before). Without an order every choice counts as before.
2. Then the app's **order** (at most five models; set by `SetAppOrder`, tool `set_app_order`, each a model of a known provider, a `sensitive` app only trusted providers; an entry the allowed list does not cover yet, or a model that costs money, so no plan and not free, and is new, neither in the order nor the fallback, widens the app like a new paid fallback: `order_needs_proof`, and only `WidenAppOrder` with a fresh proof takes it; taking an order away is widening too, see below. It adds what is missing to the allowed list, at most 40 entries; no order ever narrows that list, which stays the outer bound). With an order the model the call names does not count, and the fallback model is not used. **Without an order everything is as before:** the chosen or named model (else the default), then the fallback model on `plan_limit`.
3. With the mode `room` the order is sorted anew for each call: plan providers (Codex) by the share left in their fuller window (no reading: after those with one), then free models, then paid ones, each group in the owner's order. A call never waits for a model list to know what is free: it uses the lists kept already (unknown counts as paid) and reads a missing or old one in the background; a failed read is not tried again for five minutes.
4. A model is passed over when the app may not use it now, its provider is off, not verified, not signed in or at its limit (also the reserve) or out of credit (`no_credit`: HTTP 402, or the documented type or code of Anthropic and OpenAI for used-up credit or a spending limit; this one also lets the fallback model of an app without an order step in), it does not list the model (or the model is paid while only free ones are allowed), or it cannot take what the message carries. Each is tried once, and only before the first piece of the answer. Any other error is the answer.
5. Nothing left: the refusal of the first one that was tried.
6. `fallback: true`, the mark in the usage and the notice mean "not the first of the list". A call is booked once, under the model that answered (or, when none did, under the last one that was called).

A task choice for text that is no longer in the order is cleared when the order changes, in the same transaction; a choice still in it stays. Narrowing an app's allowed list (or making it `sensitive`) takes the entries it may no longer use out of its order, and the choices with them. An order emptied that way stays an order (an empty list, not none): nothing is released for text, every chat call gets `403 order_empty`, and the saving service answers `orderEmptied`. Taking the order away (an empty list) releases everything allowed again, so it is widening: `SetAppOrder` refuses it with `order_needs_proof` for every app that has an order, also an empty one, and `WidenAppOrder` does it with a proof. An empty list with `nothing` releases nothing instead (the same `[]` state) and needs none. Pictures and speech do not use the order.

A change may say what its sender saw (`was`, null for no order, and `wasMode`). Both services compare that under the row's lock and write nothing when the order or the mode is another one by now (`order_changed`). The app's page always sends it, so two quick presses cannot bring back a provider one of them switched off; a preset replaces the whole order and sends nothing.

### Presets

`SetAppOrder` and `WidenAppOrder` also take only a key (`preset`), and the server works out the order from the text models of **every** provider that is on for apps, not only the allowed ones (`OrderPresets`, one pure class): at most five, no doubles, only models that answer with text; a `sensitive` app gets no provider that is not trusted.

| Key | Page | Order |
|---|---|---|
| `save` | Sparsam | plan, free. **Never a model that costs money by use** |
| `even` | Ausgewogen | plan, small Anthropic, small OpenAI, free |
| `best` | Beste Qualität | strong Anthropic, plan, strong OpenAI |

Plan: the first Codex model listed. Free: the gateway's default model when it is free, else `openrouter/openrouter/free`, else the free model the model choice would suggest. Small and strong: by family name in one table in that class (Anthropic Haiku and Opus, OpenAI `gpt-N.N-mini` and plain `gpt-N.N`), the newest by the version numbers in the name; a provider without such a name is left out, and no preset picks a paid model of OpenRouter. A preset with nothing to pick is refused (`preset_empty`) and changes nothing. `ai_apps.order_preset` (migration 033) remembers the key; it is empty again as soon as the order or the mode is changed by hand or a narrowing cuts the order. Proof and allowed list are those of any order.

### The app's page

`/apps/{id}`, top to bottom: a warning when the app is blocked, a key made just now, a warning when nothing is released, the presets, "Wer macht was", the fold "Freigegeben", pictures and voices, the key and state, the entry. Every press saves at once (a plain form post; with script everything under a new key is put in place). A press made on an older order writes nothing and the page says so. A press tries `SetAppOrder` first and goes to `WidenAppOrder` only on `order_needs_proof`; the press is the confirmation.

- **Wer macht was:** one card per task the app reports (none: one card "Alle Texte"). For text with an order, "now" is the first candidate of a call that would not be passed over (`Candidates.Who` on what is left); the first one, when it is passed over, is named with why. A sheet (own address `/apps/{id}/task/{key}`) sets automatic or one released model. Speech and pictures show their own choice and offer.
- **What is left** is said per provider (`Rest`): a plan in percent up to the reserve, for the week or the hours of its fuller window; money in dollars (OpenRouter's key, or the typed amount less the estimate when every model has a price); free; else nothing.
- **Freigegeben:** one switch per connected provider (on takes the model the presets would pick, the small one), its block up and down, a sheet `/apps/{id}/models/{provider}` to add or remove models, and how the order is read. Switching off the last one releases nothing.

## Used-up credit

`429 no_credit`: the provider says its credit or a spending limit is used up. It is read from the status 402 or from a documented `type` or `code` (Anthropic `billing_error`, `enforced_spend_limit_reached`; OpenAI `insufficient_quota`, `credit_balance_exhausted` and its `*_limit_exceeded` codes), never from the text of a message. A wrong key or another 400 stays the answer it was. Anthropic answers 400 for a spending limit the owner set himself and names it only in the text, so that one is not recognized.

## What is left

`ReadRoom` (`ai.read`, for the pages) tells for every connected provider (on, and with a key where it needs one):

| Provider | What is told | Share left |
|---|---|---|
| Codex | the windows of the plan: percent used, length, reset (as the reserve reads them), and `stopAtUsed`, the reserve | 100 minus the fuller window (for apps and for `room`: up to the reserve, 0 once it stops them) |
| OpenRouter | what `GET /api/v1/key` says: `limit`, `limit_remaining`, `usage`, `usage_monthly`, `limit_reset` | of the key's limit; without one, the typed amount against `usage_monthly` |
| OpenAI, Anthropic | tokens of this gateway's calls this month (UTC) per model, and an **estimated** price | the typed amount minus the estimate, only when every model used has a price |

The prices come from OpenRouter's public list (`GET /api/v1/models`, no key, nothing is sent about anybody), matched as `anthropic/…` and `openai/…` with dots and dashes alike and dates ignored when the dated name is not listed; no price found: tokens only. The amount is typed by the owner (`SetProviderAmount`, tool `set_provider_amount`, whole US dollars a month, 0 to 10000); it stops no call. Kept: the plan 30 seconds, the OpenRouter key one minute, the price list one day. A provider that does not answer in 10 seconds or refuses is "not known", never an error. A page or the list of an app waits at most 2 seconds for the key and the prices; the read goes on and is kept.

## Purpose in a call

`/chat`, `/speech` and `/images` take an optional `"purpose"`, the `key` of a task (below). A value that is not of that shape is `400 bad_request`; an unknown one, or one of another kind, is ignored as if not sent. The model is then: the choice for the purpose (the administrator's or the app's; for the chat of an app with an order only one that is in the order), else (chat of an app with an order: the order; see [How a call finds its model](#how-a-call-finds-its-model)), else the `model` of the call, else the default (chat: the gateway's default model; pictures: the first model the app may use; speech: none). The choice widens nothing: allowed list, `sensitive`, listed model, reserve, limits and the paid switch are checked after it. A chosen speech model may not take the voice or format the app sends (`400 unsupported_input`). The effort is not chosen per task. Without `purpose` nothing changes and nothing extra is read.

## Security

- The key opens these calls and **nothing else** in the gateway: no host, no files, no settings, no other API (`/api/ai/v1` is the one reasoned exception to "every API needs a session", `ApiGuard` lets exactly this path through and the gateway checks the key). Checked by tests, and by the route list test (`RouteSecurityTests`).
- Keys have 256 bits of randomness and are stored as a SHA-256; the check compares against every stored hash in constant time. **Wrong keys are limited per address** (20 a minute): a missing key, a key of the wrong shape and a key that matches no app are counted, and while an address is blocked they are refused with `rate_limited` (`Retry-After`). **A key that is right is never refused by the block** (decision D-4 of 15 Dec: behind the proxy all apps can share one address, so one app with an old key must not lock Mail, Finance and To-Do out); to know that, a blocked address's key of the right shape (`jos_ai_...`) is still looked up with the same constant-time comparison of the stored hashes (no own cryptography; a blocked address gets the same `rate_limited` for a wrong key as for no key, so the answer tells nothing, and a key of 256 bits cannot be guessed). The lookup costs one small read per such request. A key is shown once and never again, not in an answer, a log or the audit trail.
- Requests from the server go only to the fixed provider addresses (no setting, no redirect, no proxy from the environment): no freely chosen target, so no SSRF.
- Errors of a provider are shortened to 200 characters and anything that looks like a key is cut out before an app sees them.
- The Codex program runs with an argument list, in a work folder of its own, with no environment of the gateway (not the database address, not a key). Requests the program makes of the gateway (approvals, tools) are refused. With `JULOS_CODEX_SOCKET` it runs in its own container that cannot see the gateway's data at all (next section); only then is it safe against a prompt that tries to read files.
- Limits that are fixed in code: size of a request (and of an answer: 2 million characters), 5 minutes per call, 2 calls at the same time per app, 20 wrong keys a minute per address. The address is the one the gateway sees: behind a proxy, set the trusted proxies (Settings, Security) or all apps behind it would share one address and one block (a right key still passes it, but the wrong keys of one app are counted for all).
- The messages of the API are German text for people reading a log; a program should use `code`.

## Privacy

- **What goes to the provider:** the messages (and images) the app sends, the model, effort and maximum, and the key or account of the provider. Nothing about the gateway, the app's name or the person (`X-AI-Person` stays in the gateway).
- **What the gateway stores:** only counters per day, app, provider and model: requests, ok / failed / aborted, tokens in and out, milliseconds; and, only when an app sends `X-AI-Person`, a second counter per day, label, app, provider and model (requests, tokens). The label is the key of that counter and nothing else: not in the log, the audit trail or any other table, and **never sent to the provider**. Settings show only its first 8 characters. **No text of a request or an answer** is stored or written to the log; the log names only app, model and an error code. The test `A_chat_works_as_json_and_as_a_stream_counts_tokens_and_stores_no_content` searches every table and the log for a text that was sent.
- With the **Codex bridge** the requests count against the ChatGPT plan of the account that is signed in; with the **API keys** they are billed by the provider.


## Additions of 2026-12-01 (owner's decisions)

- **OpenRouter** is a fourth provider (`openrouter/<vendor>/<model>`, split on the FIRST slash only). Free models are marked on the models page: every price of the model is 0, also the one per request (`:free` never beats a price; what cannot be read counts as paid). Its limits for free models come back as 429 and are answered as `plan_limit`, never retried. It is **not trusted**: it forwards to third parties, so an app with money, documents or health must not use it (the per-app category `sensitive`, below; a later AI-visibility setting per app builds on the same flag, `AiRules.IsTrusted`).
- **Reserve for the owner (Codex).** Setting "apps stop using Codex at N % of a plan window" (default 70, 0 to 100, on the providers page). At or above the mark an app call to Codex gets `429 plan_limit` with `resetsAt` from the window, BEFORE the bridge is called. The owner's own use outside this app is untouched. The windows come from `account/rateLimits/read`, kept 30 seconds; without a reading nothing is blocked.
- **Fallback model per app** (only for an app without an order, see [How a call finds its model](#how-a-call-finds-its-model)). One model of the app's allowed list, set by the owner (off by default). Used only when the first provider answers `plan_limit` (its own limit, or the reserve), only once per call, never for another error. The answer's `model` (and the `start` event of a stream) names the model that answered, the answer carries `"fallback": true` (a budget `warning` is never replaced by it), the usage is booked under that model. An app marked `sensitive` (money, documents, health) never falls back to a provider that is not trusted: refused when saved, and checked again at run time. **A fallback can cost money (decision D-5 of 15 Dec), so it is never quiet:** the usage row of the model that answered counts its fallback requests (`ai_usage.fallback_requests`) and the usage page marks it "Ersatzmodell" / "Fallback model"; the admins get ONE notice per app and UTC day through the bell (`FallbackNotices`, kept in `admin_notices`, so a restart does not repeat it). The budget still counts tokens, not money.
- **PDF input.** A message part `{"type":"document","mediaType":"application/pdf","data":"<base64>"}` besides pictures, for apps that may send files (`allowFiles`), at most 5 per request, inside the same body limit as pictures (12 MiB). Booked at 1500 tokens per page (page objects counted) as the lower bound for the input. OpenAI and Anthropic take PDFs through their APIs (a `file` part with a data URL, a `document` block); OpenRouter takes the same `file` part (it reads the PDF itself; per model, not verified here). The Codex bridge takes none (its app-server takes text and pictures): a provider without PDF support refuses with `400 unsupported_input`, before the call and without booking. Not verified against the real providers.

New error code: `unsupported_input` (400: a PDF or a picture for a provider that takes none; the Codex bridge takes no pictures and no PDFs). New field `fallback: true` in the answer and in the `done` event. A PDF is booked at the larger of 1500 tokens per page object and its size divided by 3000. An app marked `sensitive` cannot use a provider that is not trusted at all (403 `model_not_allowed`; its models are not listed).

## The system door `/api/system/apps` (step A4, ai side)

For the owner's centre (JulOS): a key whose entry has the scope **`apps.manage` only** (made by the owner on the apps page; it has no `ai` scope, so it gets `403 scope_missing` at `/api/ai/v1`, and an `ai` key gets `403 scope_missing` here). Same access as the gateway (bearer key, lock after wrong keys, rate per minute), same error shape.

| Call | Meaning |
|---|---|
| `POST /api/system/apps` | body `{"name","allowed":[...],"dailyTokens","monthlyTokens","ratePerMinute","allowFiles","scopes","sensitive","fallbackModel"}` (name and allowed required; defaults: 30 a minute, scope `ai`). `201` with the entry and its **key, once**. `409 name_taken`, `400 bad_request` (fields named) |
| `PUT /api/system/apps/{id}` | the same body; changes the entry, never its key. `204` |
| `DELETE /api/system/apps/{id}` | removes the entry with its usage. `204` |

Rules: an entry made here can never carry `apps.manage` (400): that is the right of a connection of connect, not of an entry, so there is no escalation and no entry of the centre to change or remove. The key is one of connect (the base's `ConnectedApps`): `401 missing_key`, `401 invalid_key` (also a revoked key and the key of an app entry), `403 scope_missing` (a key of connect without the right), `429 rate_limited` (wrong keys per address, locked by the base) and 60 calls a minute per connected app. A change that loosens needs no proof here: the owner confirmed it at the centre; the history names the managing app (`system:<name>`, events `ai.app.create`, `ai.app.edit.system`, `ai.app.delete.system`). Bodies up to 16 KiB. How JulOS gets this key: the connect protocol, next section.

## Connect: how the centre gets its `apps.manage` key (the granting half is the base's, CONTRACT-03, base 1.1)

`ai` is the **granter**, JulOS asks. The base builds the whole granting half: this app only declares the right in its options (`BaseAppOptions.Connect`, scope `apps.manage` with the consent text `connect.scope.apps_manage`) and checks the key at its door (`/api/system/apps`) with `ConnectedApps` (`Service/Apps/SystemRoutes.cs`). The page `GET /connect`, `POST /api/connect/token`, `DELETE /api/connect/me`, the steps, the limits and the list of connected apps (`/settings/connected-apps`, where a key is taken back) are the base's: see its `GUIDE.md` ("Let other apps connect"). History of a connect and of a call: the audit of the base; `system:<app name>` for the entries the centre makes here.

Moved in 0.1.0 from the app's own stopgap (tables `app_links`, `app_link_codes`, migration 006 drops them). What changed for a person: the key of the centre is no longer an entry of the app list (it is a connected app of the base) and the consent page is the base's.


## Connect: the scope `ai` (any app of the family connects to the AI directly, 2026-12-04)

Without JulOS an app asks this app itself: `GET /connect` with `want=ai` (the owner ticks "Use the AI of this app" on the consent page; owner-only like every grant of the base). JulOS stays the default and the hub of the family; it asks for the same scope and passes the answer on. The contract is the one JulOS uses as a hub, so an asking app does not care who answered.

- **The answer of the exchange** (`POST /api/connect/token`) carries, besides the connect key, `ai: {base, key}`: `base` is this app's own public origin (the one the grant named), `key` a gateway key for `/api/ai/v1` (docs above), shown once. The entry is a row of `ai_apps` tied to the connected app (`connected_app_id`), named like the app, right `ai` only, with the defaults of a new entry: 30 calls a minute, a **monthly limit of 5 000 000 tokens** (`ConnectAiKeys.DefaultMonthlyTokens`, decision D-1 of 15 Dec: an app in a loop must not burn paid tokens for days; the new-app form shows the same value first; the migration `021` gave it to the entries made earlier without one), no files, not sensitive, only the trusted providers (`codex`, `openai`, `anthropic`; never OpenRouter). The owner changes budgets, models and the rest on the apps page like for any entry (widening needs the proof there as everywhere).
- **A reconnect keeps the key** (CONTRACT-03, decision 369): when the base kept the connect key (the asker sent `keyKeep=1` and the live key of the same origin as Bearer) and the entry exists, the answer is `ai: {base, keyKept: true}`, never both `key` and `keyKept`. In every other case (a fresh connect key, the person's `newKey=1`, no entry yet) the answer has a fresh `key` and the old gateway key stops.
- **No scope, no key:** without `ai` among the rights the connected app holds now, the answer has no `ai` field and no entry is made. An app that was revoked, or that knows no address of this app, gets none either.
- **Unlinking ends the key.** `DELETE /api/connect/me` (and the administrator taking the key back in the list of connected apps) sets `revoked_at`; the base's `ConnectOptions.OnChanged` hook (decision 380) then blocks the entry and replaces its key by a random hash inside the same transaction, so the gateway key answers `401 invalid_key` at once (migration 010 dropped the stopgap trigger of 008/009). The same happens when a new connect key no longer holds `ai`. The usage history stays. Connecting again gives the entry a fresh key.
- **What the key reaches:** only `/api/ai/v1` for its own entry (own budget, own usage). It is no key of connect, so it opens neither `/api/system/apps`, nor `/api/connect/me`, nor any page. Tests: `tests/Ai.Tests/ConnectAiTests.cs`.
- Code: `Logic/Apps/ConnectAiKeys.cs`, the hooks `ConnectOptions.ExtraForAsync` and `OnChanged` set in `AiHost.Build`; texts `connect.scope.ai`.
- **Review rules (migration 009):** the entry is written only while the connection is live and holds `ai` right now (checked in the same statement, the row locked), else the answer has no `ai`. An entry the owner blocked stays blocked (no `ai` field; unblocking needs the step-up); only an entry the connection itself ended (`ended_by_connect`) is woken by a fresh connect. `keyKept` is answered only for an active entry whose key is still the one connect handed out (`issued_key_hash`); after a rotation the asker gets a fresh key. A taken name is retried up to 5 times with other pieces; a failure logs a warning (never the key). If the hook throws, the revoke, unlink or narrowing is undone with it.

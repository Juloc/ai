# Image input for apps (note for the base, 2026-12-11)

An app such as the meter reader needs "a photo in, a number out". What this app (the gateway) already has, and what is missing elsewhere.

## Already in the gateway (no change needed here)

- `POST /api/ai/v1/chat` takes a message `content` as a list of parts: `{"type":"text","text":"…"}` and `{"type":"image","mediaType":"image/png","data":"<base64>"}` ([GATEWAY.md](GATEWAY.md), "messages"). JPEG, PNG, WebP and GIF go to OpenAI, Anthropic and OpenRouter; the Codex bridge takes no pictures (`400 unsupported_input`, or the fallback model when the entry names one).
- Limits: 12 MiB per request for an app that may send files, at most 100 messages; images are booked by the provider's own token count.
- An app may send pictures only when its entry has **files allowed** (`allowFiles`). An entry made by connect (scope `ai`) has files **off** by default (`Logic/Apps/ConnectAiKeys.cs`): the owner ticks "Files" on the app's page in this app once (`/apps/<id>`), otherwise the call is `403 files_not_allowed`.

## Missing in the base (not this app's code)

1. `HubAi.AskAsync` is text only. Needed: an overload with pictures, e.g. `AskAsync(person, purpose, system, text, IReadOnlyList<(string MediaType, ReadOnlyMemory<byte> Data)> images, ct, maxTokens)`, that writes the `content` list above (Base64 in the body, never in a log or the history), refuses before the call when the sum is over 12 MiB or a type is not one of the four, and maps `files_not_allowed` and `unsupported_input` to fixed codes the app can show ("the owner must allow pictures for this app" / "this model reads no pictures").
2. The base should scale a phone photo down before sending (longest side about 1600 px, JPEG): a meter reading needs no 12 MP picture, and it saves tokens and the 12 MiB limit. If the base cannot do this without a package, the app sends the browser's resized picture (a canvas in the page's own script).
3. Ask for a strict answer form in the system text ("only the number, digits and one decimal point") and check it in the app; the model's text is data, never trusted as a number without the check.

## Until the base has it

A stopgap in the app (marked `// stopgap until base HubAi takes images (C-14)`) may call `/api/ai/v1/chat` itself with the same shapes as above (the address and gateway key of the AI connection; whether the app can read them from the base is for the base chief to say).

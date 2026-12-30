# State

Version 0.6.0-dev.29 (`Directory.Build.props`).

## What works

- Gateway for the apps, chat with tools and approvals, memory and goals, morning and evening note, suggestion cards, pictures and speech (off for every app until switched on), an app's own page (order of providers, limits, models per task).

## Open

- Claude by subscription through a bridge (not built), and base's part for the model per task: [CLAUDE-BRIDGE-PLAN.md](CLAUDE-BRIDGE-PLAN.md).
- Say "no default model" and "not allowed" apart, each with a key to the place.
- Internet with a switch in the chat, a cost page, fewer approval questions, optionally encrypted chats.
- The chat is to be drawn by base's chat part; until then the app's own chat parts stay and there is no release.
- Speech and pictures: the paid switch and limits per person ([MEDIA-PLAN.md](MEDIA-PLAN.md)).
- Base: an `embed` route for the family search; suggestion cards wait for the real JulOS route.

## Not checked

- Speech, pictures and the order of providers with a real key or the real subscription.

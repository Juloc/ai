# AI

AI is the one place where the AI of your family of apps is set up: the provider keys, the budget of every app, and what was used.

## What it does

- **One door for every app.** Your apps ask this gateway for a model; no app holds a provider key of its own.
- **Your providers.** OpenAI and Anthropic by key, or a ChatGPT sign-in through a separate container.
- **A budget for every app.** A key per app, a limit per day and month, a rate per minute, and the models it may use.
- **See what was used.** Usage per app and per person, without names leaving the apps.
- **Sign in once.** People sign in through the central sign-in of the family; the own form stays for the day it is away.

- **One door for your AI agents.** Claude Code and other agents get a key of their own and reach the tools of JulOS (hosts, terminals) through this door; JulOS keeps every rule it has.
- **Fallback and reserve.** An app can fall back to another model when a provider is at its limit; a share of your ChatGPT plan stays yours.
- **A chat of your own.** Talk to the AI in the app, pick the model, and let it use the tools of your agents; every change still asks you first.
- **PDFs and pictures** for the apps you allow, where the provider takes them.

AI is being built; the first release is not out yet.

## Install

You need Docker with Compose. In the folder of this repository:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`, enter the setup code from the log and create the first account. There is nothing to configure in files: the settings live in the app.

For anything but this machine, put a reverse proxy with HTTPS in front and set its address in the app (Settings, Installation, trusted proxies).

## More

[docs/](docs/) has the scope, the decisions and how to work on the app.

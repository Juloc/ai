# Decisions

One line each, with the reason. Newest at the bottom.

1. **Base 1.0.2 (the newest stable release on 2026-12-01).** The plan says to be born on base 1.0; `new-app.sh` took the newest release tag.
2. **Accent hue 270 (violet).** The other apps use blue, teal, green, red and orange hues; 270 is free.
3. **Roles `admin` and `owner`.** `admin` holds every permission by the base's rule; `owner` has `ai.read` and `ai.write` and is what the hub sends for the owner of the family. The hub gives its own owner `admin` in every app (SIGN-IN.md of JulOS), so `owner` is for an extra person the owner names.
4. **The example feature, the question page and the AI card of the start app are removed.** This app is the gateway, it never asks the AI through a client of its own (the base's pages `/settings/ai` and `/ask` are not in the menu and not walked).
5. **Local sign-in trial on 127.0.0.1.** App 18094, JulOS 18095, throwaway database in a probe container; both sides listen on the same host and port the browser uses, so no network alias is needed (HUB-TRIAL.md of the base needs aliases only for containers).

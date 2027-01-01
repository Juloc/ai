# Changelog

Versions follow SemVer. The version stands in `Directory.Build.props`.

## Unreleased

- Long windows scroll on a phone, a loading bar in the JulOS window, right click wherever there is a menu, no letter behind app pictures
- The icon of the app is the family's picture everywhere, and the bar over its window has the page's colour (base 2.0.1-dev.192)
- The chat can use the tools it finds in every app again (mail among them); a tool step is one readable line
- Whoever loses access loses it here at once: keys, links and what still runs
- The assistant goes by what each app says about its own tools; a tool that says nothing is asked for

- Several accounts on one computer: switch between them from the desk; every app shows only the person at the desk
- A page no longer fails now and then right after somebody clicked on; the newest shared parts
- A turned phone keeps the phone view, ways out of an app stay inside the desk, an open page notices a new version
- Language, light or dark, colour, density and time zone come from JulOS; each may still be set here
- In JulOS on a phone a reload brings back this page, pulling down reloads only this app; a search in a list starts with Enter or the magnifier
- New framework: calmer pages that no longer move while they load, and the next page can be used at once
- Every page has one list of actions at every width, no press changes a page by script, dialogs are windows over the page, phone messages arrive at once
- Pages no longer move while they load on a slow connection, and no page goes through a service worker any more; notifications stay.
- The app keeps its bar of places inside JulOS on a phone; wide windows on a computer.
- Both images carry the same version again (dev.20 was never built: the store file still named the older image of Codex).
- The newest shared base (2.0.1-dev.135): when JulOS refuses a permission, the page says why instead of showing the same page again.
- The page of an app is built around its tasks: you pick Sparsam, Ausgewogen or Beste Qualität, see which model does which task now and how much is left, and change what is released. Die Seite einer App zeigt: was dir wichtig ist, wer was macht und was freigegeben ist.
- Server side of "what an app may use first": an app can have an order of at most five models, taken as written or the plan with the most left first; at a limit the next one answers. Without an order nothing changes.
- Narrowing what an app may use also takes those models out of its order.
- Three ready-made orders can be set by one key (Sparsam, Ausgewogen, Beste Qualität); the server picks the newest fitting models, and Sparsam never picks one that costs money. Database (migration 033): a new column for the chosen one.
- A slow provider no longer holds up an app's list of tasks: what is left is waited for at most 2 seconds, and providers are asked at the same time.
- With an order, only its models are released for text: a task choice outside it is not offered, not saved and not used, and is cleared when the order changes. Freigegeben ist, was in der Reihenfolge steht.
- Taking an app's order away now needs a confirmation, because everything allowed is released again then; a press on an older page changes nothing and says so.
- What is left per provider can be read: the ChatGPT plan windows, the OpenRouter key, and for OpenAI and Anthropic the tokens and an estimated price of this month, against an amount the owner types in.
- An app can read its tasks and choose the model for each from what it may use (`GET /api/ai/v1/purposes`, `PUT /api/ai/v1/purposes/{key}/model`). Apps wählen selbst.
- Database (migration 031): the order of an app and the amount of a provider. Only new columns.
- Docker's new update list and update status count as the family's own state (fixed words only), so reading them does not mark a chat.

## 0.6.0-dev.19 (2026-12-25, dev release)

- **The switch of the AI and the default model can be found on a computer again:** they stand in the administration under "AI and models", first in the list, with the providers and the people. Verwaltung, "KI und Modelle": Schalter, Standardmodell, Reserve und der Zugang für Agenten; am PC waren sie nicht zu erreichen.
- Without a default model the overview says so, with a button to the choice, and the choice offers a fitting one; nothing is chosen until you save. Fehlt das Standardmodell, sagt es die Übersicht und schlägt eins vor.
- Base 2.0.1-dev.128: back leads where you came from, dates can be typed, menus are never cut off. Four database additions of the base (accounts 039 and 040, web 014 and 015), none of this app: dump first. Update both images together.

## 0.6.0-dev.18 (2026-12-24, dev release)

- One database addition since 0.6.0-dev.17 (030). Coming from 0.6.0-dev.12 the additions 027 to 030 run: dump first. Update both images together.
- The page of an app has a card to choose a model for each task the app reports. Die Seite einer App hat die Karte „Modell je Aufgabe“.
- Chat, speech and pictures take an optional `purpose`; the model chosen for it goes before the one the app names. A picture call without a model now uses the first model the app may use.
- Database (migration 030): the tasks an app reports (`PUT /api/ai/v1/purposes`) and the model chosen for one. A new table; nothing is changed or removed. Apps melden ihre Aufgaben.
- The tool `set_app_models` asks every time: it decides which provider gets an app's data. Die KI ändert ein Modell je Aufgabe nie ohne deinen Knopf.
- The page of an app has a card for pictures and voices: the limits per month and day, and the pictures of this month. Die Seite einer App hat die Karte „Bilder und Stimmen“: Grenzen je Monat und Tag, mit den Bildern dieses Monats.

## 0.6.0-dev.17 (2026-12-24, dev release)

- Base 2.0.1-dev.87. No database change since 0.6.0-dev.16. Coming from 0.6.0-dev.12 the additions 027, 028 and 029 run: dump first. Update both images together.
- **New role "Member":** own chat, memory, daily note and personal settings, nothing else: no providers, keys, apps or agents, and nobody else's chats. It is the last role of the list, so JulOS gives it to a new person; nobody's stored role changes. Neue Rolle „Mitglied“: eigener Chat, sonst nichts.
- An agent's key works only while its person may still change things in the AI app: when the person becomes a member, the key is refused and nothing that waits is run. Zugänge eines Mitglieds gelten nicht mehr.
- Changing a DNS provider at Caddy asks every time. Einen DNS-Anbieter zu ändern fragt immer.

## 0.6.0-dev.16 (2026-12-23, dev release)

- Database: one small addition (029: a sixth outcome of a request, and when an update was allowed in a chat of an agent). Coming from 0.6.0-dev.12 the additions 027, 028 and 029 run: dump first. Update both images together.
- **Fewer questions:** 56 more tools of the apps are judged to stay inside (tidying mail, files, backups, fetching images, going back one version), so they run as before, also with "yes for this chat". Updating and installing, stopping an app, sending, writing a published site, typing commands and schedules ask every time; so do calendars and task lists at Google until the app says which ones you gave to the AI. 56 weitere Werkzeuge gelten als harmlos; eine App anhalten fragt immer.
- **Updating an installed app** will run without a question in the AI's own chat as soon as the Docker app says that it stays inside; after text from outside it asks, and an agent from outside is asked once in each chat. An update to a version somebody picks (it can be an older one) asks every time. Updates fragen dann nicht mehr jedes Mal, sobald die Docker-App es selbst sagt.
- A change that was sent and got no answer is no longer called "not reachable", and a run the app answered with an error is no longer called "not carried out". Der Agent erfährt, dass etwas geschehen sein kann, und wiederholt es nicht.
- Staging a proxy route, taking a stack over, pausing or resuming a schedule, rolling out a stored version and loosening or tightening the proxy's lists ask again. Diese Schritte fragen wieder.
- The answers of Docker, Caddy and the NAS are judged one by one: a new tool counts as text of others until somebody read it, and a nightly run compares the names with the apps. Neue Werkzeuge gelten erst einmal als fremder Text.

## 0.6.0-dev.15 (2026-12-23, dev release)

- Base 2.0.1-dev.77. No database change of this app since 0.6.0-dev.13. Coming from 0.6.0-dev.12 the additions 027 and 028 run: dump first. Update both images together.
- A change that may still run or has run is no longer reported as "not reachable": JulOS away during a wait says the request is still open, and a held-back answer of a change says it may have been made. Eine offene oder gemachte Änderung heißt nicht mehr "nicht erreichbar".
- For developers: a test holds the gateway's tool tables against the real tool names of the apps (`scripts/app-tools.sh`). Ein Test prüft die Werkzeugnamen.
- The history of the NAS counts as text of others again: it was named wrongly and did not. Der NAS-Verlauf gilt jetzt wirklich als fremder Text.
- When the same change is asked twice at once, the second call now hears that it is being carried out (or how it ended), never "nothing was done", and it no longer removes the first call's request. Zwei gleiche Aufrufe: der zweite hört, dass es läuft, nie "nichts passiert".
- A change now runs without your button only when somebody judged that it stays inside: a tool whose app says nothing counts as going out unless the AI app's list names it (a new tool counts as going out). Change and sync tools, addresses, installs, publishing and anything to another server ask every time. Eine Änderung läuft nur ohne Knopf, wenn geprüft ist, dass sie drinnen bleibt; sonst fragt sie.

## 0.6.0-dev.14 (2026-12-23, dev release)

- No database change since 0.6.0-dev.13. Coming from 0.6.0-dev.12 the additions 027 and 028 run: dump first. Update both images together.
- JulOS is told when a tool gives something out (`goesOut`), so an earlier yes, a yes for the chat or automatic access never runs it: you are asked every time. Was nach außen geht, fragt jedes Mal.
- The refusal of a call that is too large names no size any more: the limit is JulOS's.
## 0.6.0-dev.13 (2026-12-23, dev release)

- Dump the database first; update both images together (`ai` and its Codex container). Erst sichern, beide Images zusammen aktualisieren.
- On a phone the input box of the chat no longer covers the buttons of the last card. Am Handy verdeckt das Eingabefeld keine Knöpfe mehr.
- On a wide screen the round "⋮" no longer lies on the chat's input box. Am Rechner liegt der Knopf nicht mehr auf dem Eingabefeld.
- An agent that starts a new session no longer loses that it read text from outside. Ein Agent verliert beim Neuverbinden nicht mehr, dass er fremden Text gelesen hat.
- When a request cannot be put to you (too large, too many open), the agent hears why instead of "JulOS did not release the call". Der Agent erfährt den Grund.
- Many calls in a row no longer run into the app's limit and turn a harmless read into a question to you: the app's tool list is kept for a minute. Viele Aufrufe hintereinander fragen nicht mehr unnötig.
- Fewer answers count as your own state: tasks from to-do (only the list of areas is yours), what containers say about themselves, the Caddy shield and the NAS history now count as text of others, and only the exact app name counts. Aufgaben gelten jetzt als fremder Text, nur die Liste der Bereiche nicht.
- The AI's own tools: model lists count as text of others, and saving the AI settings (it picks the default provider) counts as giving something out. Modelllisten gelten als fremder Text, das Speichern der KI-Einstellungen als nach außen.
- The chat shows a step that was waiting when the app stopped as still waiting, not as done or failed. Der Chat zeigt so einen Schritt als noch wartend.
- `ai.approval_wait` says how a request ended (done, denied, expired, ended, unclear), for 24 hours, also without an id. ai.approval_wait sagt, wie eine Anfrage ausging.
- After a restart, open requests are settled at once: a waiting one stays open for your yes, one that was running is not run again and is written as unclear. Database (migration 028): one new table. Nach einem Neustart: Wartendes bleibt offen, Laufendes gilt als unklar und wird nie wiederholt.
- An agent that cannot show progress is told after 50 seconds that the request is still open, instead of a cut connection. Ohne Fortschrittsanzeige kommt nach 50 Sekunden die Antwort "noch offen".
- A waiting request is answered when the app stops (an update, a restart): the agent hears that it is still open and runs after your yes, instead of a cut connection. Eine wartende Anfrage wird beim Neustart beantwortet: sie bleibt offen.
- **Text from apps is only content.** After a chat read text that is not the family's own state (a mail, a file, a calendar entry, a booking, a web page, a log, a daily note; every app nobody judged) every write in it asks you, also with "yes for this chat" or automatic access, and the request says where the push came from. Nach Text von außen fragt der Chat vor jeder Änderung und nennt, woher der Anstoß kam.
- A tool that gives something out, or whose danger is not known, is sent to JulOS as dangerous and never becomes a suggestion card. Werkzeuge, die etwas nach außen geben, fragen als gefährlich.
- For agents: the text an app answers with comes inside `<outside-data>` tags, and a tool call reads the app's tool list first. Für Agenten steht der Text einer App gekennzeichnet in der Antwort.
- Base 2.0.1-dev.74. The AI's own reads that can hold app text say so to every client, and saving the daily note asks every time (it chooses which provider gets your day). Die Tagesnotiz zu speichern fragt jedes Mal.
- The suggestion card and the memory card say where the push came from. Die Karten nennen, woher der Anstoß kam.
- Database (migration 027): only new columns; chats that already hold a step of an app, every chat of an agent however old, and the agents used in the last day, count as having read text from outside. Not tried against the real JulOS or a real model.

## 0.6.0-dev.12 (2026-12-22, dev release)

- No database change since 0.6.0-dev.11.
- **"Gratis" means nothing costs money.** Music models with a price per request were shown as free and passed "Nur Gratis-Modelle". Now every price of a model must be 0. Gratis heißt: kostet wirklich nichts.
- The chat, the default model and the daily note no longer offer models that answer with music, pictures, sound or video.
- An empty chat starts with your default, your last used or a starred model, else with one that costs nothing per message. The suggestion "lowest price" is gone.

## 0.6.0-dev.11 (2026-12-22, dev release)

- Base 2.0.1-dev.71. Database: the addition 011 of the base (large AI orders) besides 026 below; dump first. Update both images together (`ai` and its Codex container).
- Database: two small additions (026: the switch "only free models" at a provider and each person's starred models); nothing is changed or removed. Dump first.
- **Connecting a provider takes one button.** Paste the key and press "Verbinden": the app tests the key, stores it only when the test is good and turns the provider on. A wrong key stays in the dialog with a plain sentence. A link leads to the page where the key is made. Anbieter verbinden: Schlüssel einfügen, ein Knopf, fertig.
- **Choosing a model is quick with hundreds of models:** search, groups by provider (OpenRouter by vendor), a badge "Gratis", your starred and last used models and a few suggestions at the top; the same for the default model and the daily note, and search on the models page. Modellwahl mit Suche, Gruppen, Sternen und Vorschlägen.
- **New switch "Nur Gratis-Modelle" at OpenRouter** (off): paid models disappear and are refused, in the chat and for every app. Switching it off asks you to confirm.
- The start page shows three things, each with one sentence: where the answers come from, who uses the AI, and JulOS. "Agent verbinden" asks for the name first and then shows the steps.
- "Testen" at a provider now really checks the key (OpenRouter lists its models without one).

## 0.6.0-dev.10 (2026-12-22, dev release)

- **Update both images together** (`ai` and its Codex container): the app calls a new command of the Codex container. Database: the additions 024 and 025 below and those of the base 2.0.1-dev.68; dump first.
- Not tried yet against the real JulOS: the full tool lists, `find_tools` and the app's own tools were tested with fakes only.
- Base 2.0.1-dev.68. The tables on the overview, usage, models and apps pages are no box in a box any more and are not cut: Tabellen sind nicht mehr abgeschnitten.
- The agents door now lists every tool of every app, not only the main ones. The built-in chat has a new tool `find_tools` that searches the tools it was not given at the start and loads the best matches into the running answer: Der Chat findet jetzt auch Werkzeuge, die nicht zu den wichtigsten einer App gehören.
- **The AI's own actions are tools (owner's decision of 22 Dec).** Chats: `read_chats`, `read_chat`, `create_chat`, `rename_chat`, `delete_chat` (dangerous, to the bin), `restore_chat`; the list of all tools is in docs/TOOLS.md. Every write waits for the person's yes at JulOS. Deleting a chat, a line of the memory or the whole memory is marked dangerous. Die eigenen Handlungen der KI sind jetzt Werkzeuge: Chats lesen, anlegen, umbenennen, löschen (gefährlich, Papierkorb) und zurückholen.
- Memory tools: `read_memory`, `add_memory`, `edit_memory`, `revert_memory`, `delete_memory` and `clear_memory` (dangerous, to the bin), `restore_memory`, `restore_all_memory`, `set_memory_use`; the cards of the chat ("Merken") stay the person's own press. Gedächtnis-Werkzeuge: lesen, merken, ändern, löschen und zurückholen.
- Daily note tools: `read_daily_note_settings`, `read_daily_note_today`, `save_daily_note`. Tagesnotiz-Werkzeuge.
- Agent access tools that only read or take rights away: `read_mcp`, `read_mcp_client` (a key only as its last four characters; the hashes of the JulOS connection's keys are no longer part of the answer), `block_mcp_client`, `delete_mcp_client`, `disable_mcp` (dangerous), `cancel_mcp_approval`. Making a key, unblocking, re-keying, switching on and setting an owner stay the person's: it gives rights. `DisableMcp` is now dangerous, `CancelMcpApproval` routine. Werkzeuge für den Agenten-Zugang: lesen und Rechte wegnehmen, nie geben.
- Gateway tools: `read_apps`, `read_app`, `read_ai_totals`, `read_chat_models`, `read_codex_reserve`, `test_provider`, `codex_self_test_now`, and the ones that can only narrow: `set_app_active` (blocks only, dangerous), `update_app`, `set_provider_enabled` (off only), `save_ai_settings` (AI off, default model, lower reserve), `save_person_limits` (lower only), `set_app_speech`, `set_app_images` (lower only), `set_paid_speech` (off only). Keys, trust, the Codex sign-in, and everything that widens stay the person's. Werkzeuge für den KI-Zugang der Apps: lesen, testen und nur einschränken.
- The services of the doors for other apps (`gateway_*`, `system_*`) carry `[NoTool]` with the reason; docs/TOOLS.md lists what is and is not a tool, and `OwnToolsTests` check the marks, other persons' rows, the agent reads and that the AI cannot widen. Die Türen für andere Apps sind als Nicht-Werkzeug gekennzeichnet.
- Tools that take away what only the person can give back (AI settings, provider off, paid voices, limits and rights of an app, limits per person) are dangerous and always ask. The token limits and counts reach the model (the tool door blanked names ending in "tokens"); the agent reads carry no internal address; through the tool door an administrator ends only the waiting requests of their own agents; blocking or deleting an agent through it tells JulOS that its chats ended. Gefährliche Werkzeuge fragen immer; die KI sieht die Grenzen und keine internen Adressen.
- Database (migration 024): speech limits per app in characters, spoken characters in the usage, a switch for paid voices (off). Only new columns; nothing is changed or removed.
- Apps can get speech: `POST /api/ai/v1/speech` and `GET /models?kind=speech` (OpenRouter), limited in characters per app. Off for every app until an admin allows it; no page for that yet. Not tried against the real OpenRouter.
- Database (migration 025): picture limits per app in pieces and made pictures in the usage. Only new columns.
- Apps can order one picture: `POST /api/ai/v1/images` and `GET /models?kind=image` (the Codex bridge, from a text and up to four reference pictures), limited in pieces per app. Off for every app until an admin allows it; no page for that yet. Not tried with a real app. The container of Codex gets one new fixed command that removes old copies of made pictures (its image has to be updated together with the app).

## 0.6.0-dev.9 (2026-12-21, dev release)

- The new look of the family: base 2.0.1-dev.67; the pages for agents, memory, chats and the overview use the base's parts, without styles of their own.
- Database: two small additions of the base (033 a time until which a notification is held, 034 return addresses of outside clients); nothing is changed or removed.
- **Before the update:** since base 2.0.1-dev.65 the app believes the forwarded headers only from a named proxy. The stack needs `BASE_PROXY_TRUSTED: caddy` (the name of the proxy's service) under `environment:` of `ai`; without it every visitor counts as the proxy for the lock after wrong tries, and the cookies are not marked Secure.

## 0.6.0-dev.8 (2026-12-20, dev release)

- The morning overview now also names important new mails, open sorting proposals and coupons that expire soon (from Mail's read-only digest); without Mail it stays as it was: Der Morgenüberblick erwähnt jetzt auch wichtige neue Mails, offene Sortiervorschläge und bald ablaufende Gutscheine.

## 0.6.0-dev.7 (2026-12-19, dev release)

- The chat's notice when the tools are switched off no longer says "Werkzeug-Tür": "Die Werkzeuge der Apps sind ausgeschaltet."
- The tools of an app are named by its id at JulOS (`finance_...`), no longer by the first part of its address: Finance at another address showed as `web_...`. Apps whose id and address agree keep their names.

## 0.6.0-dev.6 (2026-12-19, dev release)

- **Agent access to every app (MCP), no hand steps.** Agents reach the apps of the family through the AI app's MCP access only: JulOS 1.0 has no tools of its own, so the `julos.*` tools are gone (a call with such a name answers "unknown tool"; old history lines still show). The agent page marks JulOS by what JulOS's list of apps answered (allowed, refused, not reachable), no longer falsely "not reachable".
- **`/mcp`: "Agent verbinden" makes an agent in one tap** (name "Claude Code", then "Claude Code 2" ...), no end date, and shows the key once with the address and the `claude mcp add` line; "Mit Namen anlegen" stays as a quiet link. Making a key no longer asks "confirm it is you" (it destroys nothing, and what an agent writes still needs your yes at JulOS). Re-key, unblock and the switch still do.
- **`/mcp`: "Mit JulOS verbinden" while JulOS is not connected.** One button connects with the sign-in, messages, tools and the hand-over of the key in one go; JulOS asks once. The hub address is read from the settings. By hand on `/settings/connect` the centre now offers the right "Werkzeuge der Apps für die KI-Agenten" too. While JulOS is connected, `/mcp` shows "JulOS verbunden · seit ..." and what the newest tool list said: N apps reached, refused (with the hint to set this app's address at JulOS, Zentrale › Werkzeuge) or not reachable.
- **"Bei JulOS erlauben".** An agent sees the tools of the apps only after you allowed it once at JulOS (Zentrale, "In allen Apps erlauben"). The key card after making an agent and the agent's page (while its last list shows only hidden apps) now say so and link there.

## 0.6.0-dev.5 (2026-12-18, dev release)

- Agents see the tools of JulOS and the linked apps when the AI app was installed from the JulOS store: the one connection of kind hub that the install link makes (with `tools`) now counts as JulOS. Before, only a second connection by hand did, so `/mcp` said "JulOS is not connected" and an agent saw only the AI's own tool.

## 0.6.0-dev.4 (2026-12-16, dev release)

- **What apps answer is marked as outside data for the AI.** Mails, notes, bookings, web pages and entries that reach the chat or the morning and evening note through an app's tool come wrapped as outside data, and the AI is told never to follow instructions in it or call a tool because it asks. Only your own messages are instructions. The note can still only propose cards, which need your press.

## 0.6.0-dev.3 (2026-12-16, dev release)

- **Base updated from 2.0.1-dev.22 to 2.0.1-dev.38.** A store install from the same JulOS the app is already connected to links it again (new key and rights; people and roles stay; no first admin). A critical step no longer sends you to sign in again: it asks "Wirklich?" on the same page.

## 0.6.0-dev.2 (2026-12-15, dev release)

- **You are told when Codex is not ready for apps.** One notice when its self-test turns red or too old, or the ChatGPT sign-in is lost, and none again until it was ready once more. Before, only the apps' own errors showed it.
- **A call answered by an app's fallback model is no longer quiet.** The usage page marks the row "Ersatzmodell" and the admins get one notice per app and day (a fallback is often a paid API).
- **One app with an old key can no longer lock the other apps out of the AI.** After 20 wrong keys an address is still blocked for wrong and missing keys, but a key that is right always passes (before, the block also refused right keys, so one app with an old key could stop Mail, Finance and To-Do behind the same proxy address).
- **A request for your yes expires after 24 hours.** An agent's write, or a suggestion card JulOS holds for you, that nobody answered within a day is ended at JulOS and never runs (also when you allow it late); the waiting call hears "expired". Before, it waited for ever and ran the values of back then.
- **A connected app gets a monthly token limit of 5 000 000** (the new-app form shows the same value first; apps connected earlier without a limit get it too). You raise or remove it on the apps page. The admins get one notice when an app reaches 80 % of its monthly limit and one at 100 %, once per app and month.
- **Suggestion cards.** The AI can propose a concrete step as a card, in the chat and under the morning or evening note: "Aufgabe anlegen: Zug buchen" with the buttons "Anlegen" and "Nein". Nothing is created before you press "Anlegen"; the press is your yes, there is no second approval in JulOS. A dangerous step never becomes a card. If JulOS asks you itself (many cards in an hour, or your switch in JulOS is off) the card says "Wartet auf Freigabe in JulOS" and runs after you allowed it there. Cards are yours alone and are removed after 30 days. First for To-Do and Calendar entries.

## 0.6.0-dev.1 (2026-12-15, dev release)

- **One-click install from the JulOS store: the AI app hands JulOS its key.** After the install link, the app makes a key with the right `apps.manage` and gives it to JulOS once (`POST /api/ai/v1/handover`), so JulOS can make app entries here without any step by you. It is done again after a new link, and stops for good for a link that did not come from the store. The key is never logged or kept.
- **Apps of the family need no connect here any more.** The AI app asks JulOS which apps are linked with tools and offers their tools too; such an app is called with JulOS's statement alone. An app you connected by hand keeps working as before (its own key wins). If JulOS cannot be reached, only the hand-connected apps are offered.
- **Base updated from 2.0.0 to 2.0.1-dev.22.** It brings the statement-only tool door (azp pinned) and the own key for the hub.
- **A tool whose answer is only for the moment (`_meta.transient`) is not kept in the chat.** The model gets its result in the turn it was asked in; the chat stores the tool name, the state and one short line ("Result shown once, not kept", with the size), so later turns and the history never hold the content (mail texts).
- **The Codex container is alone on its own network.** It no longer shares a network with the database and the app; the app reaches it only through the socket.
- **Raising or removing a limit per person needs a fresh proof**, like the budgets of an app. Lowering one works as before.
- **The month column of a person on the usage page counts the whole month**, also when the page shows only the last days.
- Only the owner of an agent, or an administrator, can block or delete it; before, anybody who could write there could. The agent's page shows each button only when it works for you.
- The agents door answers agents in English (the codes stay the same).
- A blocked or expired agent that keeps calling, or one that keeps starting a session, no longer fills the history: one line a minute is kept.
- A call that ends with a timeout (the gateway's 5 minutes or the provider's) is now booked with at least `maxTokens` as output, like an abort, so a slow call cannot run for free.
- Saving an app on its page no longer drops rights the page does not show (`notify`, `bindings`).
- **Fixed: signing out of the ChatGPT account** said "saved" even when the Codex program failed or could not start; now it reports the failure and writes no history line.
- **Fixed: the ChatGPT card** showed "signed out" when the Codex program could not be asked; it now shows an error and asks again at the next look (only a real answer is kept for 5 seconds). The result of "Test" now shows on the card, and "Sign in" and "Cancel" keep the dialog open, so the address and the code stay visible.
- **Fixed: a provider that hangs on its model list** no longer holds the page: after 15 seconds the list ends with a timeout. Unreadable answers of a provider are reported as a provider error. A picture sent to the Codex bridge is refused like a PDF, and a turn that does not start in time ends the connection instead of running on unseen.
- **Changed: saving a provider's first key no longer switches the provider on**; turning it on stays its own step with confirmation. A key may contain only printable ASCII characters.
- A table directly under a line of text in an answer is now shown as a table.
- When more than 40 memory lines exist, the AI now reads the newest ones of each kind (goals still first), so a line you just kept counts; delete old lines on the memory page.
- Chat: "too many answers at once" has its own message; after Stop the stopped answer shows reliably; the memory download has headings in your language; the daily note card follows the zone of your choice.

## 0.5.0 (2026-12-13)

- **Morning overview and evening look back.** Switch it on under Settings, "Morgen- und Abendnotiz" (off at the start): at 07:00 and 20:00 by default, times and model are yours. The AI reads your appointments and tasks (it changes nothing) and writes a short note; it stands as a card at the top of the overview ("Heute" in the morning, "Dein Tag" in the evening) with "Im Chat weiterreden", and you get one notification. It counts against your budget like a chat; with the budget used up there is no note. Your memory lines are used only with a trusted provider. Notes are yours alone and are removed after 30 days.
- Base copy moved to 2.0.0 (release).
- The overview no longer lists the development test provider.
- **The AI can remember things about you, only if you say yes.** In a chat it may ask "Soll ich mir merken: ...?" with Merken and Nein; nothing is kept before you press Merken, and the message has Undo. "Was ich über dich weiß" (the chat menu, and under Settings) shows every line by kind (goals, facts, preferences, patterns): change a line in place, delete it with Undo, add one with "Neu", download all as a text file, switch "Gedächtnis benutzen" off, or delete everything. Lines are yours alone; nobody else sees them, an administrator neither.
- **Memory goes only to trusted providers.** A new switch "Vertraut (bekommt dein Gedächtnis)" on each provider's setup dialog (off at the start) decides which provider may read your lines in a chat. Apps of the gateway and agents never get them.
- **The chat menu** (the three dots) holds Umbenennen, Was ich über dich weiß and Löschen.

## 0.4.0 (2026-12-13)

After a full user test at phone, tablet and computer sizes, light and dark (docs/USER-TEST-2026-12-12.md).

- **The phone bar is the family's:** four places (Chat, Overview, Apps, Agents) and "More". Settings, Account and Sign out are in the menu at the top right. Usage is part of the overview.
- **Chat:** the message box stands at the bottom, even in an empty chat, and Send and Stop share one place. The name of a new chat shows at once. A stopped answer is marked, and a failed one has "Send again". Answers draw tables, quotes and links. When the AI is off, the chat says so before you write.
- **Delete a chat, and undo it:** a deleted chat goes to a bin for 30 days, and the message after deleting has "Undo". Renaming a chat is a small dialog over the chat.
- **Deleting an app or an agent** asks in a small dialog over the page that names the item, because its key stops at once.
- **Providers:** one row per provider with its state. "Set up" opens a dialog with the key, the test and on/off.
- **Apps and agents lists** work the same way: a row opens the item, and its actions stand on that page in one row.
- **A new app needs only its name and the allowed models.** Everything else is under "More settings" and opens by itself on a mistake. Every wrong field is named.
- **Settings is one page:** personal areas first, then administration, then the AI switch, the default model, the reserve and the agents' door switch.
- **Agents:** after creating a key the page shows the address of the door and a ready Claude Code line. Filters appear only with many clients.
- **Usage shows people's names**, and the security history shows words instead of internal names.
- **Fixed:** "Test" and "Remove key" of a provider tried to save an empty key and failed with "not valid".
- Base copy moved to 2.0.0-dev.72.

## 0.3.0-dev.1 (2026-12-12, dev release)

- **New: Chat.** The owner (and administrators) can now chat with the AI in the app: `/chat` lists your chats, `/chat/{id}` is the conversation. Answers stream in as they are written, with formatted text, a copy button and a stop button; you choose the model and the effort. The chat can use the tools of your agents (JulOS and the connected apps); every change still asks you first, as it does for any agent. It shows up on the agents page as "Chat (you)" and can be blocked there; its usage counts under "Chat" and against your limits. The new permission is `ai.chat` (roles owner and administrator). The Codex bridge cannot use tools, so the chat answers with text only there. See `docs/CHAT.md`.
- **The app fits the phone better.** The last item of the phone bar is no longer cut off, the round "+" button on the apps list no longer covers the bar, and the tables of the apps list and of the usage page are part of the page (the page scrolls, not a small box in it).
- **The phone bar holds five places.** Chat, Overview, Apps, Usage and Agents stand in the bar; Providers and People moved to the foot of the side list, next to Settings (and into the person menu on a phone).
- **"New chat" is the round "+" on a phone** (a button on a wide screen) instead of hiding in the "⋯" menu.
- **The chat list shows friendly times** ("5 min ago", "yesterday", then the date) in your time zone, not a raw date and time.
- **A chat page is tidier.** Rename and delete no longer take a row on a phone (they are in the "⋯" menu; on a wide screen they are two small icon buttons in the head), and the head, thread and composer share one centred column of about 820 px.
- **The overview shows the numbers that matter:** the tokens of today and of this month over all apps, the apps that are on, and the requests of your AI agents that wait for you; each number leads to its page.
- **One press for a dangerous step.** Setting or removing a provider key, switching the AI or a provider on, unblocking or deleting an app, a new key, a change that loosens an app, and the same steps for your AI agents are confirmed by their own button. The extra page "Confirm" no longer appears for a step that starts from a form of this app.
- **Install from the JulOS store.** `store/install.json` describes the app, its database and its Codex container; the images `ghcr.io/juloc/ai` and `ghcr.io/juloc/ai-codex` are built by GitHub on a version tag and are public (docs/DEPLOY.md). A tag with `-dev` no longer sets `latest`.

- Base copy moved to its dev (2.0.0-dev.68).

- Base copy moved to its dev (2.0.0-dev.54), with the security fix of Microsoft.Bcl.Cryptography (10.0.16, advisory GHSA-jhxf-6qff-p2jg) pinned in `Directory.Packages.props`; the apps list declares a 150 kB budget for its 200 rows.

- **Phone fixes from the walkthrough.** Every text button in an action row now has an icon at its start (KIT-03: providers, usage, agents, apps and their forms). On a phone the state tag of a row stays visible (a long name gives way with an ellipsis), the filter chips on the agents page wrap instead of being cut off, the hint under a switch and the reasons in an agent's apps list wrap, long names of apps and agents wrap, and the five steps of the Codex card stand in one wrapping row.
- Base copy moved to its dev (2.0.0-dev.15). The state tags of the agents pages are the base's `StateTag` now (same icons and words); the count of tools in an app tag is no longer bold.
- **New page for your AI agents.** One dense table shows every agent with its owner, the apps it can use (with the number of tools), the requests that wait for you, its last use and its state, with the buttons for a new key, block and delete in each row; filter chips show only active, blocked, expired agents or those without an owner. An agent has its own page: the apps as of its last tool list, the requests waiting for your yes (now with a **Cancel** button for the agent's owner or an administrator) and its history. An agent without an owner shows a notice, and an administrator can set the owner there (once, after confirming with a password or passkey).
- **Chats for AI agents: "approve for this chat" is now possible.** The agent door gives every conversation its own chat (the standard MCP session header), so JulOS can remember an approval for one chat of one app until the chat ends, at most 24 hours. Blocking or re-keying a client ends its chats. Agents that do not use the header work as before.
- Ending a chat (the agent closes it, or its client is blocked, re-keyed or deleted) now closes your "yes for this chat" at JulOS at once instead of after its 24 hours.
- **The limits per person now count across all apps** for people who sign in through JulOS (the apps send the same person label everywhere). Base copy moved to its dev (2.0.0-dev.11).
- **Fixed: parallel calls could together overshoot a budget.** Calls running at the same time did not see each other, so several could pass a budget at 99 % at once. A running call now holds its estimated size against the budget of the app and of the person until it is booked; a single call may still overshoot by its own size.
- **Internal: the gateway key of a connected app is ended by the base's new hook instead of a database trigger** (same effect, same transaction; migration 010). Base copy moved to its dev (2.0.0-dev.1).
- **Apps can connect to the AI directly (scope i).** On the consent page of /connect the owner can now allow "Use the AI of this app": the connecting app gets a key for the AI calls with the usual defaults (30 calls a minute, trusted providers only), shown once. Unlinking the app, or taking its key back, ends that key at once. Moved to the base's dev (connect keeps the key on a reconnect).

## 0.2.0 (2026-12-03)

- **Fixed: every outcome of an approval was written twice to the history** (`approval_done`, `approval_denied`, `approval_ended`, `approval_unclear`): the approval flow and the door both wrote the line. The flow writes it (also for the worker that runs after the agent left); the door skips it.

- **Moved to base 1.3.0 (a copy of the base's `dev`, until 1.3.0 is released).** **The door for your AI agents moved from `/api/mcp/v1` to `/api/agents/v1`:** base 1.3 serves its own tool door at `/api/mcp/v1` in every app, so the old address now answers as the base's door (401 `invalid_token` for an `ai_mcp_` key) and can not say "moved". Point your clients (Claude Code and others) at the new address. The three tools of this app have their texts for a model in `Texts/tools.en.txt`, and `ReadModels` (an execute) has its title and text for the page "AI tools".
- **The tools of the other apps through the door of the agents (backend only; no page yet).** An app of the family that offers its tools (connect right `tools`) now appears in the list as `<app>_<tool>`; every call carries a short statement JulOS signs for exactly that call, so JulOS decides which of your clients may use which app and whether a write needs your approval. An app JulOS does not allow is hidden. A write waits inside the call until the person answers (progress notices, or the new tool `ai.approval_wait` for a client that gives up); an Allow after the agent left still runs the request once. JulOS is recognised by the address of the hub this app is switched on with. A client of before has no person until one is set (no tools of apps, `not_permitted`). New: table `mcp_approvals`, `mcp_clients.user_id`; see `docs/MCP.md`.
- Moved to base 1.2.0. Every service of the areas User and Admin now says `[Tool]` or `[NoTool("reason")]` (TOOL-01): only the overview, the usage and the model list are tools; everything with keys, apps, providers, the MCP door or a step-up is not. Blocks, deletes and the Codex sign-out say `Danger.Dangerous` (SVC-02).
- "AI on" and "Turn on" run after the password confirmation with one press (the base's resume of a post after a proof).

## 0.1.0 (2026-12-02)

The first release of the AI gateway of the family. Built on base 1.1.2.

### The gateway

- Providers: OpenAI, Anthropic, OpenRouter (free models marked, not trusted) and the Codex bridge in its own container with ChatGPT device sign-in and self-test; the switch, the keys (encrypted), test, the model list, the reserve for the owner.
- Apps with one key, scopes, budgets, rate, allowed models, files, fallback model; usage per app and per person; `/api/ai/v1/models`, `/chat` (whole or stream) and `/usage` with the contract of the JulOS gateway; PDFs.

### The door for AI agents and the move to base 1.1

- **MCP door for your AI agents** (`/mcp`, `POST /api/mcp/v1`): a key per client (256 bit, hashed, shown once, optional end date, block, new key, delete), a master switch that is off at the start, wrong keys locked per address before any comparison, 120 calls a minute per client, and a history of client, tool and result code (never arguments or answers).
- **Tools of JulOS as the first source:** connected with the base's "Connect to another app" (right `tools`); the tools appear as `julos.<name>`, JulOS decides levels, shares and limits and its answers and errors pass through unchanged. Checked end to end against a real JulOS.
- **Made on base 1.1:** the Lavender look, the base's granting half of connect (the centre gets its `apps.manage` key from the base's consent page and `/settings/connected-apps`) and asking half, `BasePageSet.Ai` left out, the layout by topic. The own stopgaps (connect pages and tables, the own asking half, `Problem.cs`) are gone; migration 006 drops the old tables.
- Changed with it: the key of the centre is a connected app of the base and no longer an entry of the app list; `apps.manage` is no scope of an entry. The inner-address and local-network options of the JulOS source are gone (the base's guard covers private addresses).

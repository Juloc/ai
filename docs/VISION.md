# AI: the north star

The owner, 12 Dec: the apps and the AI should help him make his life better, so that he is happier and healthier. The AI app is the **life agent** of each person. The family apps are where its knowledge comes from, and it keeps its **own knowledge for each person**.

## The picture

- **One agent for each person.** The chat in the AI app is the place where a person talks to it. It knows that person's goals, preferences and what it has learned, and it never knows anything about another person.
- **The apps are the sources.** To-Do, Calendar, Mail, Files, Finance, and later health and life each own their data and offer tools. The AI reads through these tools and acts through them. No app's data is copied into the AI app.
- **Nothing happens behind the person's back.**
  - Reading is free, as far as the person allows it for each source.
  - Every write, send or entry in another app is a card, and only the person's press runs it.
- **Its own memory.** The AI keeps what it learned about the person, in short sentences. The person sees all of it on one page and can change or delete any line. An administrator cannot read another person's memory, and it is never shared between people.

## Patterns, and finding joy without buying

The owner, 12 Dec: the AI recognises his patterns and helps him not to buy rubbish, and to find positive things another way, so that he builds money and a life.

- **Patterns.** Examples: buying to lift the mood, at certain hours, after a long day or a full calendar. The AI finds them from Finance and Belege (what, where, how much; the hour comes from Belege, since bank rows carry only the day), Calendar and To-Do (how full the day was), and later health (sleep, mood). It looks only at that person's own data.
- **A pattern is a memory line.** It is saved only after his press ("Mir fällt auf: … Soll ich mir das merken?"). It stands on the memory page, where he can change or delete it.
- **Gentle, never preachy.** At most one hint a day:
  - Before, when the hour and the kind of day fit a known pattern ("Langer Tag heute. Lust auf einen Spaziergang statt Shopping?").
  - After, without blame ("Das war der dritte Kauf diese Woche nach 22 Uhr. Willst du ein Sparziel dafür?").
  - No numbers in the push text.
  - It can be switched off at any time.
- **Joy without money.** The weekly look back (Sunday) names what went well that cost nothing: a walk, a training, time with family, tasks done. The source is the apps' own entries.
- **Savings goals that grow.** The AI proposes a goal as a card ("Was du diesen Monat nicht ausgegeben hast: 120 € → Ziel Urlaub?"). His press makes it in Finance, and the morning overview shows it growing. The money stays in Finance; the AI never moves money.
- **Off by default.** Finance and Belege data reach the AI only after the person turns their read tools on in that app. Their answers are handled like mail text: not kept in the chat, and sent only to the trusted provider.

## The owner's answers (12 Dec)

| Question | Answer |
|---|---|
| How it learns | It asks "Soll ich mir merken: …?" and saves only after his press. Everything is on one page, where he can change or delete it. |
| Health data | Off until the person turns it on in the health app. After that, it goes only through a trusted provider and only the range a question needs. |
| Weekly quests | The AI app makes them, using all it knows (goals, calendar, tasks). The life app counts XP and levels. |
| How often it speaks up | A morning overview, and an evening look back (three sentences on the day and what helps tomorrow). |

## What exists (version 0.4)

- The chat, with providers, models, effort, images and stop.
- Tools through JulOS and the connected apps, with the approval card for every write and at most 8 tool rounds.
- The agents door for outside agents, the app keys, budgets and usage per person.

## What is missing, and where it belongs

| Part | Belongs in | Notes |
|---|---|---|
| Memory for each person (page, "remember this?" card, use in every chat) | **AI** | table `memories` with `user_id`; DATA-03 test that no other person and no admin reads it; goes into the system line of each chat |
| Goals (a few, in the person's own words) | **AI** | a kind of memory line, shown first |
| Morning overview and evening look back | **AI** | runs on a timer for each person; reads through the tools; one notification each, with no values in the push text |
| Suggestion cards ("Aufgabe anlegen", "Termin eintragen", "Quest annehmen") | **AI** | a press calls the other app's tool through JulOS |
| Trusted provider for sensitive sources | **AI** | a provider marked as trusted in the settings; health tools and mail text go only to it, never as a fallback to another provider |
| Weekly quests (three each Monday) | **AI** makes them, **life** keeps them | AI proposes, the person accepts each card, and life's tool creates the quest. life counts and checks it; its own numbers-only call is no longer needed |
| XP, levels, streaks, ranks, rewards, badges | **life** | unchanged |
| Body and routine record, what may be shared | **health** | unchanged. It offers read tools for the person, off until that person turns them on |
| Mailbox, password, IMAP/SMTP | **Mail** (own app) | the AI only uses Mail's tools |
| Pattern finding, hints, weekly "joy without money", savings goal cards | **AI** | patterns are memory lines; at most one hint a day; can be switched off |
| Finance tools: read bookings, budgets, forecast and net worth (they exist); still missing are sums per category, weekday or month, savings goals (read and add), and the switch for each person | **Finance** | off until the person turns them on; never IBANs, account numbers or a share's data; answers marked not kept |
| Belege read tools: receipts with time, shop and items | **Belege** | off until the person turns them on; answers marked not kept |
| Tools of To-Do, Calendar, Files | each app | a read tool and write tools behind JulOS approvals |

## Order

1. **Release 0.4** (tonight): the user test fixes.
2. **Memory and goals:** the page, the "remember this?" card, and use in the chat. This needs nothing from the other apps.
3. **Morning overview and evening look back:** from To-Do and Calendar first, because their tools exist.
4. **Suggestion cards:** task, appointment.
5. **Trusted provider**, then **Mail** and **health** as sources, once those apps have their tools.
6. **Weekly quests to life**, once life has a tool for quests.
7. **Patterns and savings goals**, once Finance and Belege have their read tools (and the trusted provider exists).

**Decided (12 Dec, the owner's answer in this chat):** one coach, in the AI app. It looks across all apps. Finance drops its own coach panel and shows its numbers, budgets and savings goals.

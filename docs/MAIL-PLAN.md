# Mail access: pointer

Mail is its own family app (the owner's decision, 12 Dec). Its plan is `docs/PLAN.md` in the repository `mail`. It owns the mailbox, the app password, IMAP, SMTP and the mail proposals.

The AI app's part (see [VISION.md](VISION.md)):

- **Morning overview and evening look back.** Built from Mail's read tools. The overview is the AI's own words, kept 7 days, and he can delete it at once.
- **Cards.** Every draft, move and send is a card that shows Mail's preview live. It runs only after his press, every time.
- **To-Do and Calendar suggestions.** What the AI finds in mail becomes a card, and a press calls those apps' tools.
- **No mail text kept.** Answers of Mail's read tools are not stored in the chat: base will add a "transient" flag, and until then every tool of the app "mail" is treated so, as a stopgap naming base. Mail text goes only to a provider the person marked as trusted, never to another as a fallback.

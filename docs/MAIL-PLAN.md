# Mail access: plan

The owner's wish (12 Dec): the AI reads his mail and helps him put his life in order. Built after the current version is released.

> **Changed (12 Dec, the owner's decision):** mail becomes its own family app with its own chief; the AI reaches it only through Mail's tools, like To-Do and Calendar. The mail parts below (mailbox, password, IMAP, SMTP, MailKit) move to the Mail app. The AI keeps the chat side: the morning overview, the approval cards and the suggestion cards.

## The owner's answers (12 Dec)

- **Mailbox:** Gmail, through IMAP and SMTP with an app password that the owner makes at Google and types into the AI himself.
- **What the AI may do:** read, sum up, sort into folders, write drafts and send; every outward or changing step (send, move, delete a draft) waits for his click on that one mail.
- **When it reads:** a short overview of the new mail every morning, and whenever he asks in the chat.
- **Package:** MailKit (MIT) for IMAP, SMTP and the mail format; the owner said yes.

## How it works

1. **Way in.** A settings section "Mail": address, server (Gmail filled in), the app password as a hidden field that is never shown again. The password is kept encrypted by the base's key store, like a provider key. A chat never types it (C-07). A "Test" button opens the mailbox read-only and says how many mails are unread.
2. **Reading.** IMAP, opened read-only (`EXAMINE`) for reading. The AI gets mail tools in the chat: list new mail, read one mail, search. The text of a mail goes to the person's chosen AI provider only when the morning overview runs or when he asks; the overview names which provider read it.
3. **Steps that change something.** Draft (IMAP append to "Entwürfe"), move into a folder, send (SMTP). Each is an approval card in the chat with the full mail or the move shown; one press runs it, nothing runs on its own. Every step is written to the history.
4. **On the server stays:** the address, the encrypted app password, the ids of mails already summed up (so the overview shows only new ones), the last 7 morning overviews, and the approvals with his answers. No copy of the mailbox, no mail text in the database.
5. **Other family apps.** What the AI finds (a task, an appointment) becomes a suggestion card: "Aufgabe in To-Do anlegen" or "Termin in Kalender eintragen". On his press the AI calls that app's tool through JulOS, the same tool door and approvals as every tool. No app reads the mailbox itself.
6. **Switching off.** One switch in the settings turns mail off at once; "Entfernen" deletes the stored password (with a confirm).

## Steps

| Step | What | Done when |
|---|---|---|
| M1 | Settings section, encrypted app password, test button, MailKit | test against a local IMAP test server with made-up mail; pages looked at |
| M2 | Read tools in the chat and the morning overview | the fake provider sums up made-up mail; overview shows only new mail |
| M3 | Draft, move and send as approval cards | each runs only after the press; history lines; local test server only |
| M4 | Suggestions to To-Do and Calendar through JulOS | a press makes the task and the appointment in the live apps (live check with the owner) |

The first live test with his real mailbox is done by the owner himself: he enters the app password.

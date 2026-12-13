# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

- **A hidden "do" beat the pressed button (13 Dec).** The provider key form had a hidden `do=key` and buttons with their own `do` (Test, Remove key); the form data's first `do` wins, so Test and Remove saved an empty key and said "not valid". Prevent: a form with several steps gives every step only to its button (`Name = "do", Value = ...`, the saving button first so Enter saves), never a hidden `do` as well.
- **A timing test turned the check red under load (13 Dec).** The Markdown test allowed 3 s for a hostile run of 600,000 marks; at a machine load of about 40 it took 3.7 s (1.4 s alone). Why: the limit measured the speed of the machine, while the test guards against a parser that grows faster than linear, which would take hours. Prevent: a time limit in a test guards growth and sits far above a linear run (now 30 s); a red timing step is a fault to explain, never "green alone".

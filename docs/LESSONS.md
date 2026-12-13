# Lessons

What went wrong in this app, so it happens once (DOC-06). Three lines each: what happened, why, what prevents it now. Read this and `base/LESSONS.md` before work. Nothing private (SEC-06).

- **A hidden "do" beat the pressed button (13 Dec).** The provider key form had a hidden `do=key` and buttons with their own `do` (Test, Remove key); the form data's first `do` wins, so Test and Remove saved an empty key and said "not valid". Prevent: a form with several steps gives every step only to its button (`Name = "do", Value = ...`, the saving button first so Enter saves), never a hidden `do` as well.

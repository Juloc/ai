-- Speech (docs/MEDIA-PLAN.md, slice S1): limits in characters, never converted into tokens. An app without a month limit may not speak (so no app of today gets anything new); a day limit is optional and never above the month
-- (checked by the service). The usage counts the characters of the text, never the text or a voice clip. Paid speech models are off until an admin switches them on.
alter table ai_apps
  add column speech_day_chars   bigint null check (speech_day_chars > 0),
  add column speech_month_chars bigint null check (speech_month_chars > 0);
alter table ai_usage add column speech_chars bigint not null default 0 check (speech_chars >= 0);
alter table ai_usage_person add column speech_chars bigint not null default 0 check (speech_chars >= 0);
alter table ai_settings add column paid_speech boolean not null default false;

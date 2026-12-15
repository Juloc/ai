-- D-5 (15 Dec): how many of the requests of a usage row were answered by the app's fallback model (the first model was at its limit). The usage page marks a row with fallback_requests > 0. A counter only, never a text.
alter table ai_usage add column fallback_requests integer not null default 0 check (fallback_requests >= 0);

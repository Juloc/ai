-- Pictures (docs/MEDIA-PLAN.md, slice S3 b): limits in pieces, never converted into tokens or characters. An app without a month limit may not order pictures (so no app of today gets anything new); a day limit is optional
-- and never above the month (checked by the service). The usage counts the pieces, never the prompt, a reference or a picture.
alter table ai_apps
  add column image_day   bigint null check (image_day > 0),
  add column image_month bigint null check (image_month > 0);
alter table ai_usage add column images bigint not null default 0 check (images >= 0);
alter table ai_usage_person add column images bigint not null default 0 check (images >= 0);

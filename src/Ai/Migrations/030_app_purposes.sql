-- One model per task (docs/MEDIA-PLAN.md, section 3, slice S5): the tasks an app reports with its key (PUT /api/ai/v1/purposes) and the model the administrator chose for one. The names come from the app. A task the app no longer
-- reports is deleted unless it has a choice; then it stays unlisted (not shown, not applied), so the choice survives an old version of the app.
create table ai_app_purposes (
  app_id  uuid    not null references ai_apps (id) on delete cascade,
  key     text    not null,
  kind    text    not null check (kind in ('text', 'speech', 'image')),
  name_de text    not null,
  name_en text    not null,
  model   text    null,
  listed  boolean not null default true,
  primary key (app_id, key)
);

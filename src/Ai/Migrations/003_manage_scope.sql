-- The scope apps.manage (step A4): the key of the owner's centre (JulOS) may make, change and remove app entries through /api/system/apps. New value in the list of scopes.
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (cardinality(scopes) > 0 and scopes <@ array['ai', 'notify', 'bindings', 'apps.manage']::text[]);

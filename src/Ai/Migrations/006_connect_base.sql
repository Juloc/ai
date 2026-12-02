-- Base 1.1 (CONTRACT-03): the base grants the keys of connect itself (tables connected_apps and connect_codes), so the stopgap tables of this app go. The centre's key is a connection, no longer an entry of ai_apps,
-- so the scope apps.manage leaves the list of the scopes of an entry (an old entry that had it is removed: nothing was released with it).
drop table if exists app_link_codes;
drop table if exists app_links;
delete from ai_apps where 'apps.manage' = any(scopes);
alter table ai_apps drop constraint ai_apps_scopes_check;
alter table ai_apps add constraint ai_apps_scopes_check check (cardinality(scopes) > 0 and scopes <@ array['ai', 'notify', 'bindings']::text[]);
-- the source JulOS is the base's connection with the right tools now (app_connections): its address, its key and its sealing are the base's
drop table if exists mcp_sources;

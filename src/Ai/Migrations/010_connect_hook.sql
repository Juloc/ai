-- The base's hook ConnectOptions.OnChanged (decision 380) now ends the gateway entry of a connected app inside the transaction of the revoke, unlink or narrowing (ConnectAiKeys.EndAsync),
-- so the stopgap trigger of 008/009 (C-14) goes. The columns ended_by_connect and issued_key_hash stay: they are the app's own markers.
drop trigger if exists connected_apps_end_ai_key on connected_apps;
drop function if exists ai_apps_end_connect_key();

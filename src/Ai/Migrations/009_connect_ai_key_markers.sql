-- Review fixes of 008. Two markers on the entry of a connected app:
--   ended_by_connect  the connection ended the entry (revoked, or no longer holds "ai"): only such an entry may be woken by a fresh connect. An entry the owner blocked stays blocked until the owner unblocks it (that needs the step-up).
--   issued_key_hash   the hash of the key connect handed out: "key kept" is only true while the entry's key is still that one (the owner may have rotated it since).
-- STOPGAP (C-14): the trigger exists because the base has no hook that runs inside the revoke, unlink or narrowing transaction. When the base's ConnectOptions.OnChanged(tx, app, scopesBefore, scopesAfter) is there, the app switches
-- to it and this trigger goes (a new migration drops it).
alter table ai_apps add column ended_by_connect boolean not null default false, add column issued_key_hash bytea;

create or replace function ai_apps_end_connect_key() returns trigger language plpgsql as $$
begin
  if new.revoked_at is not null or not ('ai' = any (new.scopes)) then
    update ai_apps set ended_by_connect = ended_by_connect or active, active = false, key_hash = sha256(convert_to(gen_random_uuid()::text || gen_random_uuid()::text, 'UTF8')), key_hint = ''
      where connected_app_id = new.id;
  end if;
  return new;
end $$;

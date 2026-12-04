-- The connect scope "ai": an app that connects here (the base's connect, granting half) and is granted "ai" gets a gateway key for /api/ai/v1, the same kind of key an entry of ai_apps has.
--   ai_apps.connected_app_id  the connected app (table connected_apps of the base) this entry was made for; null for an entry the owner made by hand. At most one entry per connected app. If the connected app
--                             row is deleted the entry goes with it.
-- The key must never outlive the connection. The base has no hook for "unlinked" (DELETE /api/connect/me) or "taken back" (the list of connected apps), so the database does it in the same transaction:
-- when a connected app is revoked, or no longer holds the right "ai" (a new key that holds only other rights), its entry is blocked and its key is replaced by the hash of a random value, so the old key
-- is no key at all (invalid_key, not just blocked). The usage history of the entry stays.
alter table ai_apps add column connected_app_id uuid references connected_apps (id) on delete cascade;
create unique index ai_apps_connected_app on ai_apps (connected_app_id) where connected_app_id is not null;

create function ai_apps_end_connect_key() returns trigger language plpgsql as $$
begin
  if new.revoked_at is not null or not ('ai' = any (new.scopes)) then
    update ai_apps set active = false, key_hash = sha256(convert_to(gen_random_uuid()::text || gen_random_uuid()::text, 'UTF8')), key_hint = ''
      where connected_app_id = new.id;
  end if;
  return new;
end $$;

create trigger connected_apps_end_ai_key after update of revoked_at, scopes on connected_apps
  for each row execute function ai_apps_end_connect_key();

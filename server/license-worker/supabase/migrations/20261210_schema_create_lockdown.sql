-- ============================================================================================================
-- NOT APPLIED. Draft of 2026-12-10. Run it only after a backup of the database (Supabase dashboard, Database, Backups,
-- or pg_dump) that was checked. Nothing in the Worker depends on it.
-- ============================================================================================================
--
-- What it does: takes the right to CREATE objects in the schemas "public" and "extensions" away from the roles the
-- publishable key and Supabase Auth use (anon, authenticated) and from PUBLIC (every role).
--
-- Why: account_call() and account_set_password() run with search_path = public, extensions, so they find crypt() and
-- gen_salt() by name. A role that could create a function public.crypt(text, text) would be called by them in place of
-- pgcrypto's. Today no one but the owner can run SQL (PostgREST does not run DDL, and the tables and functions refuse
-- anon and authenticated), so this is defence in depth, not the fix of an open hole.
--
-- What it does not touch: no table, no row, no function body, no grant to service_role or postgres. Members, password
-- hashes, sessions, licences, orders and subscriptions stay exactly as they are. It adds no query to any request.
--
-- Safe to run twice. Takes a few milliseconds. The rollback is at the end (commented out).

begin;

-- what the roles had before, for the record (shown in the SQL editor's result; keep a copy with the backup)
select r.rolname as role, s.nspname as schema, has_schema_privilege(r.rolname, s.nspname, 'CREATE') as could_create
from pg_roles r cross join pg_namespace s
where r.rolname in ('anon', 'authenticated') and s.nspname in ('public', 'extensions')
order by 1, 2;

revoke create on schema public from public, anon, authenticated;
do $$
begin
  if exists (select 1 from pg_namespace where nspname = 'extensions') then
    execute 'revoke create on schema extensions from public, anon, authenticated';
  end if;
end $$;

-- the check: stop (and roll back) if either role can still create there
do $$
declare
  r text;
  s text;
begin
  foreach r in array array['anon', 'authenticated'] loop
    foreach s in array array['public', 'extensions'] loop
      if exists (select 1 from pg_namespace where nspname = s) and has_schema_privilege(r, s, 'CREATE') then
        raise exception 'SystemBoost: % can still create in schema %, stop here', r, s;
      end if;
    end loop;
  end loop;
end $$;

commit;

select 'schema create rights locked down' as result;

-- ------------------------------------------------------------------------------------------------------------
-- ROLLBACK (only if something that the owner set up on purpose needs anon/authenticated to create objects; nothing
-- of SystemBoost does). Give back only what the first SELECT above showed as true:
--
--   grant create on schema public to anon, authenticated;
--   grant create on schema extensions to anon, authenticated;
-- ------------------------------------------------------------------------------------------------------------

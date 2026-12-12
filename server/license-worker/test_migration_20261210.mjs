// The draft migration supabase/migrations/20261210_schema_create_lockdown.sql on real Postgres (PGlite) over
// supabase/accounts.sql with a row in it: it applies twice, keeps every row and hash, removes CREATE from anon and
// authenticated, and the account functions still run for service_role. It is NOT applied to the live database.
//   node test_migration_20261210.mjs
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { PGlite } from "@electric-sql/pglite";
import { pgcrypto } from "@electric-sql/pglite/contrib/pgcrypto";

const pg = new PGlite({ extensions: { pgcrypto } });
await pg.exec(`CREATE SCHEMA extensions; CREATE ROLE anon NOLOGIN; CREATE ROLE authenticated NOLOGIN; CREATE ROLE service_role NOLOGIN BYPASSRLS;
               GRANT CREATE ON SCHEMA public TO anon, authenticated; GRANT CREATE ON SCHEMA extensions TO anon;`);   // as a project may have it
await pg.exec(readFileSync(new URL("./supabase/accounts.sql", import.meta.url), "utf8").replace("notify pgrst, 'reload schema';", ""));
await pg.exec("SET ROLE service_role");
const signed = (await pg.query(`select public.account_call('signup', $1::jsonb) as r`, [JSON.stringify({
  id: "alice1", pw: "a".repeat(64), proof: "p".repeat(64), session: "s".repeat(64), invite: "", ticket: false, ip: "i".repeat(32),
  consent: "2026-11-18 x", gone: "g".repeat(64), signupsPerIp: 5, signupsPerHour: 100, sessionDays: 90, sessionsKept: 5, inviteMax: 50,
  ticketPercent: 10, ticketDays: 30 })])).rows[0].r;
await pg.exec("RESET ROLE");
const snap = async () => JSON.stringify((await pg.query("select * from public.accounts order by id")).rows) +
                         JSON.stringify((await pg.query("select * from public.account_sessions order by token")).rows);
const before = await snap();
assert.ok(before.includes("alice1"), "a member exists before: " + JSON.stringify(signed));
const can = async (r, s) => (await pg.query(`select has_schema_privilege('${r}', '${s}', 'CREATE') as c`)).rows[0].c;
assert.equal(await can("anon", "public"), true);
const sql = readFileSync(new URL("./supabase/migrations/20261210_schema_create_lockdown.sql", import.meta.url), "utf8");
assert.ok(/NOT APPLIED/.test(sql.split("\n")[1]), "marked not applied");
await pg.exec(sql);
await pg.exec(sql);   // twice
for (const r of ["anon", "authenticated"]) for (const s of ["public", "extensions"]) assert.equal(await can(r, s), false, r + " " + s);
assert.equal(await snap(), before, "members, hashes and sessions unchanged");
await pg.exec("SET ROLE service_role");
const ping = (await pg.query("select public.account_call('ping', '{}'::jsonb) as r")).rows[0].r;
assert.ok(ping && typeof ping === "object", "account_call still runs for service_role");
await pg.exec("RESET ROLE");
await pg.exec("grant create on schema public to anon, authenticated;");   // the rollback
assert.equal(await can("anon", "public"), true);
console.log("migration 20261210 tests passed");

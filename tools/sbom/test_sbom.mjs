// Checks SBOM.json against the project files and THIRD_PARTY_NOTICES.txt. node tools/sbom/test_sbom.mjs
// (add --regen to also rebuild it in memory and compare; needs the .NET SDK). Exit 1 on a failure.
import assert from "node:assert/strict";
import { existsSync, readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { ROOT, SBOM_PATH, buildSbom, findProjects, packageReferences, serialize } from "./make_sbom.mjs";

let passed = 0, failed = 0;
function test(name, fn) {
  try { fn(); passed++; console.log(`ok    ${name}`); }
  catch (e) { failed++; console.log(`FAIL  ${name}\n      ${e.message}`); }
}

const sbom = JSON.parse(readFileSync(SBOM_PATH, "utf8"));
const comps = sbom.components;
const prop = (c, n) => (c.properties ?? []).find(p => p.name === `systemboost:${n}`)?.value ?? "";
const nuget = new Map(comps.filter(c => c.purl?.startsWith("pkg:nuget/") && prop(c, "direct")).map(c => [`${c.name}@${c.version}`, c]));
const notices = readFileSync(join(ROOT, "THIRD_PARTY_NOTICES.txt"), "utf8").replace(/\r\n/g, "\n");
const sections = new Set([...notices.matchAll(/^={20,}\n(\d+)\. /gm)].map(m => m[1]));

test("CycloneDX 1.5 header", () => {
  assert.equal(sbom.bomFormat, "CycloneDX");
  assert.equal(sbom.specVersion, "1.5");
  assert.equal(sbom.version, 1);
  assert.ok(sbom.metadata.component.version, "app version");
});

test("app version matches SystemBoost.App.csproj", () => {
  const v = /<Version>([^<]+)<\/Version>/.exec(readFileSync(join(ROOT, "app/SystemBoost.App/SystemBoost.App.csproj"), "utf8"))[1];
  assert.equal(sbom.metadata.component.version, v);
});

test("every PackageReference of every project is in the SBOM with its version", () => {
  const projects = findProjects();
  assert.ok(projects.length >= 5, `found ${projects.length} projects`);
  let n = 0;
  for (const p of projects)
    for (const r of packageReferences(p)) {
      n++;
      assert.ok(nuget.has(`${r.id}@${r.version}`), `${r.id} ${r.version} (${p}) missing`);
      assert.equal(prop(nuget.get(`${r.id}@${r.version}`), "direct"), "true", `${r.id} not marked direct`);
    }
  assert.ok(n >= 6, `only ${n} PackageReference found`);
});

// The runtime inside SystemBoost.exe is the one of the SDK in global.json. Microsoft.NET.ILLink.Tasks always has that
// runtime's version, so a new SDK without a new runtime entry here (and new notices) fails.
test("the .NET runtime entry matches the SDK in global.json", () => {
  const sdk = JSON.parse(readFileSync(join(ROOT, "global.json"), "utf8")).sdk;
  assert.match(sdk.version, /^\d+\.\d+\.\d+$/);
  assert.equal(sdk.rollForward, "disable", "the SDK must be exact, or the shipped runtime is unknown");
  const runtime = comps.filter(c => c.name.includes("Microsoft.NETCore.App.Runtime"));
  assert.equal(runtime.length, 1);
  assert.ok(prop(runtime[0], "note").includes(`SDK ${sdk.version},`), `runtime note does not name SDK ${sdk.version}`);
  const illink = comps.find(c => c.name === "Microsoft.NET.ILLink.Tasks");
  assert.equal(runtime[0].version, illink.version);
  assert.equal(runtime[0].version.split(".")[0], sdk.version.split(".")[0]);
  assert.ok(notices.includes(`as shipped in the runtime pack ${runtime[0].version}`), "section 10 of the notices is from another runtime");
});

test("every package restored for a project (project.assets.json) is in the SBOM", () => {
  let checked = 0;
  for (const p of findProjects()) {
    const assets = join(dirname(p), "obj", "project.assets.json");
    if (!existsSync(assets)) continue;
    const libs = JSON.parse(readFileSync(assets, "utf8")).libraries ?? {};
    for (const [key, lib] of Object.entries(libs)) {
      if (lib.type !== "package") continue;
      const [id, ver] = key.split("/");
      const hit = [...nuget.keys()].some(k => k.toLowerCase() === `${id}@${ver}`.toLowerCase());
      assert.ok(hit, `${id} ${ver} from ${assets} missing`);
      checked++;
    }
  }
  if (checked === 0) console.log("      (no project.assets.json: restore first for this check)");
});

test("components: unique bom-ref, name, version, licence, use", () => {
  const refs = new Set();
  for (const c of comps) {
    assert.ok(!refs.has(c["bom-ref"]), `duplicate ${c["bom-ref"]}`);
    refs.add(c["bom-ref"]);
    assert.ok(c.name && c.version, `${c["bom-ref"]} name/version`);
    assert.ok(Array.isArray(c.licenses) && c.licenses.length, `${c.name} licence`);
    assert.ok(["shipped", "optional-build", "build", "test", "server", "not-in-windows"].includes(prop(c, "use")), `${c.name} use`);
    assert.ok(["required", "optional", "excluded"].includes(c.scope), `${c.name} scope`);
  }
});

test("every shipped component points at a section of THIRD_PARTY_NOTICES.txt that exists", () => {
  assert.ok(sections.size >= 15, `found ${sections.size} sections`);
  for (const c of comps.filter(c => prop(c, "use") === "shipped")) {
    const n = prop(c, "notice");
    assert.ok(n, `${c.name} has no notice section`);
    for (const s of n.split(",")) assert.ok(sections.has(s), `${c.name}: section ${s} not in THIRD_PARTY_NOTICES.txt`);
  }
});

test("shipped NuGet packages are named in THIRD_PARTY_NOTICES.txt", () => {
  for (const c of nuget.values()) {
    if (prop(c, "use") !== "shipped") continue;
    // Avalonia.* parts are listed under section 1; SkiaSharp/HarfBuzzSharp native assets under 3 and 4
    const base = c.name.replace(/\.NativeAssets\.Win32$/, "");
    assert.ok(notices.includes(base), `${c.name} not named in THIRD_PARTY_NOTICES.txt`);
  }
});

test("only permissive or listed licences ship", () => {
  const ok = /^(MIT|Apache-2\.0|BSD-[23]-Clause|LicenseRef-[A-Za-z0-9.-]+)$/;
  for (const c of comps.filter(c => prop(c, "use") === "shipped")) {
    const l = c.licenses[0].expression ?? c.licenses[0].license.id ?? c.licenses[0].license.name;
    assert.ok(ok.test(l), `${c.name}: ${l} needs a look (copyleft or unknown)`);
  }
});

test("THIRD_PARTY_NOTICES.md lists every section of THIRD_PARTY_NOTICES.txt", () => {
  const md = readFileSync(join(ROOT, "THIRD_PARTY_NOTICES.md"), "utf8");
  for (const s of sections) assert.ok(new RegExp(`^\\| ${s} \\|`, "m").test(md), `section ${s} missing in the .md table`);
});

if (process.argv.includes("--regen"))
  test("SBOM.json is what make_sbom.mjs writes now", () => {
    assert.equal(readFileSync(SBOM_PATH, "utf8").replace(/\r\n/g, "\n"), serialize(buildSbom()));
  });

console.log(`${passed} passed, ${failed} failed`);
process.exit(failed ? 1 : 0);

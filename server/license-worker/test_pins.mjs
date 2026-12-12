// Packages from npm that the checks and the release .cmd run: one exact version with a hash, installed from the lock
// file without install scripts; and the job that builds the installer installs none.
//   node test_pins.mjs
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";

const root = fileURLToPath(new URL("../../", import.meta.url)), read = p => readFileSync(root + p, "utf8").replace(/\r\n/g, "\n");
for (const dir of ["server/license-worker", "build/windows/wrangler"]) {
  const pkg = JSON.parse(read(dir + "/package.json")), lock = JSON.parse(read(dir + "/package-lock.json"));
  for (const [name, v] of Object.entries({ ...pkg.dependencies, ...pkg.devDependencies })) {
    assert.match(v, /^\d+\.\d+\.\d+$/, `${dir}: ${name} ${v} is not one exact version`);
    assert.equal(lock.packages["node_modules/" + name].version, v, name + ": package.json and package-lock.json differ");
  }
  for (const [name, p] of Object.entries(lock.packages)) if (name) {
    assert.match(p.integrity || "", /^sha512-/, `${dir}: ${name} has no hash`);
    assert.ok(p.resolved.startsWith("https://registry.npmjs.org/"), `${dir}: ${name} comes from ${p.resolved}`);
  }
}
// no command that takes "the newest version" of anything
const files = [".github/workflows/build.yml", ".github/workflows/mac-smoke.yml", ...readdirSync(root + "build/windows").filter(f => /\.(ps1|mjs)$/.test(f)).map(f => "build/windows/" + f),
               ...readdirSync(root + "build/windows/templates").map(f => "build/windows/templates/" + f), "docs/HOTFIX.md", "server/license-worker/README.md"];
for (const f of files) read(f).split("\n").forEach((l, i) => {
  if (/^\s*(#|\/\/|rem )/.test(l) && !/\.md$/.test(f)) return;
  if (/\bnpx\b/.test(l) || /\bnpm("?,? ?@?\(?"?|\s+)(i|install|add|exec)\b/.test(l) && !/@\d+\.\d+\.\d+/.test(l)) assert.fail(`${f}:${i + 1} installs an unpinned package: ${l.trim()}`);
  if (/\bnpm(\.cmd)? ci\b/.test(l)) assert.ok(l.includes("--ignore-scripts"), `${f}:${i + 1} lets install scripts run`);
});
const yml = read(".github/workflows/build.yml"), job = name => { const at = yml.indexOf(`\n  ${name}:\n`); assert.ok(at > 0, "job " + name); const rest = yml.slice(at + 1), end = rest.slice(1).search(/\n  [a-z-]+:\n/); return end < 0 ? rest : rest.slice(0, end + 1); };
assert.ok(!/npm|prerelease_check|setup-node/.test(job("windows").replace(/^\s*#.*$/gm, "")), "the job that builds the installer runs no npm and no checks");
assert.ok(job("prerelease").includes("prerelease_check.ps1 -Ci") && /needs: \[tests, windows-tests, prerelease, windows\]/.test(job("release")), "a release waits for the checks");
for (const m of yml.matchAll(/uses: (\S+)/g)) assert.match(m[1], /@[0-9a-f]{40}$/, "an action without a commit hash: " + m[1]);
console.log("pinned packages: all passed");

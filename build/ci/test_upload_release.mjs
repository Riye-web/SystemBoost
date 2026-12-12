// build/ci/upload_release.sh with stand-ins for vpk and gh: a new draft, one that broke off half way, a release that is
// public already, GitHub not answering; that no path publishes anything (the owner's PC does, after signing); and that the checksums check_release.ps1 asks for are not optional in build.yml.
//   node build/ci/test_upload_release.mjs        (needs bash)
import assert from "node:assert/strict";
import { spawnSync } from "node:child_process";
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, join } from "node:path";
import { fileURLToPath } from "node:url";

const here = fileURLToPath(new URL(".", import.meta.url)), top = mkdtempSync(join(tmpdir(), "sb-upload-")), unix = p => p.replace(/\\/g, "/");
let n = 0;
const ok = (c, what) => { assert.ok(c, what); n++; };
try {
  const bin = join(top, "bin"), dir = join(top, "out"), log = join(top, "log.txt"), state = join(top, "state");
  mkdirSync(bin); mkdirSync(dir);
  for (const [f, t] of Object.entries({ "assets.win.json": '[{"RelativeFileName":"SystemBoost-win-Setup.exe","Type":"Installer"},{"RelativeFileName":"SystemBoost-0.9.0-full.nupkg","Type":"Full"}]',
                                        "assets.win-beta.json": '[{"RelativeFileName":"SystemBoost-0.9.1-beta.1-full.nupkg","Type":"Full"}]', "releases.win.json": "{}", "releases.win-beta.json": "{}", "RELEASES": "x", "SystemBoost-0.8.22-full.nupkg": "the previous one, only for the delta" })) writeFileSync(join(dir, f), t);
  writeFileSync(join(bin, "vpk"), `#!/bin/bash\necho "vpk $*" >> "${unix(log)}"\n`);
  writeFileSync(join(bin, "gh"), `#!/bin/bash\ns=$(cat "${unix(state)}")\nif [ "$2" = view ]; then case "$s" in none) echo "release not found" >&2; exit 1;; down) echo "error connecting to api.github.com" >&2; exit 1;; *) echo "$s"; exit 0;; esac; fi\necho "gh $*" >> "${unix(log)}"\n`);
  for (const f of ["vpk", "gh"]) chmodSync(join(bin, f), 0o755);
  const run = (s, tag, channel, commit = "") => {
    writeFileSync(state, s); writeFileSync(log, "");
    const env = { ...process.env }; for (const k of Object.keys(env)) if (k.toLowerCase() === "path" && k !== "PATH") delete env[k];
    env.PATH = bin + delimiter + (process.env.PATH || process.env.Path);
    const bash = process.platform === "win32" ? "C:/Program Files/Git/bin/bash.exe" : "bash";
    const r = spawnSync(bash, ["-c", `export PATH="$(cygpath -u "$1" 2>/dev/null || echo "$1"):$PATH"; shift; exec bash "$@"`, "x", unix(bin), unix(join(here, "upload_release.sh")), "o/r", "tok", tag, channel, unix(dir), commit], { encoding: "utf8", env });
    return { code: r.status, out: r.stdout + r.stderr, log: readFileSync(log, "utf8").trim().split("\n").filter(Boolean) };
  };
  let r = run("none", "v0.9.0", "win");
  ok(r.code === 0 && r.log.length === 1 && /^vpk upload github .*--tag v0\.9\.0 .*--channel win$/.test(r.log[0]), "new: a draft made by vpk\n" + r.out + r.log);
  r = run("none", "v0.9.1-dev.5", "win-dev", "abc");
  ok(r.code === 0 && /--channel win-dev --pre --targetCommitish abc$/.test(r.log[0]), "a dev run names its commit\n" + r.log);
  r = run("true", "v0.9.0", "win");
  ok(r.code === 0 && !r.log.some(l => l.startsWith("vpk") || /delete/.test(l)), "half done: vpk is not asked again, nothing deleted\n" + r.out);
  const up = r.log.filter(l => l.startsWith("gh release upload")).map(l => l.split("/out/")[1].split(" ")[0]);
  assert.deepEqual(up, ["SystemBoost-win-Setup.exe", "SystemBoost-0.9.0-full.nupkg", "RELEASES", "releases.win.json"], "this release's files, the feed last"); n++;
  ok(r.log.every(l => !l.includes("upload") || l.includes("--clobber")) && /edit v0\.9\.0 --prerelease=false --title/.test(r.log.at(-1)), "a stable release, still a draft");
  r = run("false", "v0.9.0", "win");
  ok(r.code !== 0 && r.log.length === 0 && /::error::.*public already/.test(r.out), "a public (signed) release: nothing is changed\n" + r.out);
  r = run("true", "v0.9.1-beta.1", "win-beta");
  ok(r.code === 0 && / --prerelease --title/.test(r.log.at(-1)), "a beta stays a prerelease\n" + r.log.at(-1));
  r = run("down", "v0.9.0", "win");
  ok(r.code !== 0 && r.log.length === 0, "GitHub does not answer: nothing is tried");
  const publishes = /--publish|--draft=false|--latest/, sh = readFileSync(join(here, "upload_release.sh"), "utf8").split(/\r?\n/).map(l => l.split(/\s+#|^#/)[0]).join("\n");
  const yml = readFileSync(join(here, "../../.github/workflows/build.yml"), "utf8").replace(/\r\n/g, "\n"), at = yml.indexOf("- name: Add SHA256SUMS.txt"), step = yml.slice(at, yml.indexOf("\n      # The public release-only", at));
  const code = yml.split("\n").map(l => l.split(/\s+#|^#/)[0]).join("\n");
  ok(!publishes.test(sh) && !publishes.test(code), "CI publishes nothing: every release it makes is a draft");
  ok((code.match(/SHA256SUMS\.txt was not uploaded/g) || []).length === 2 && !/::warning::SHA256SUMS/.test(code), "nor is it optional in the release repository: nothing without it is signed");
  ok(/::error::SHA256SUMS/.test(step) && /exit 1/.test(step) && !/::warning::/.test(step), "without its checksums the release is not complete: the job fails and can be run again");
} finally { rmSync(top, { recursive: true, force: true }); }
console.log(`release upload tests passed (${n} checks)`);

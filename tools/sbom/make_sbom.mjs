// Writes SBOM.json (CycloneDX 1.5) at the repository root. No npm packages: Node 18+ and the .NET SDK in global.json.
//   node tools/sbom/make_sbom.mjs           restore the app projects, then write SBOM.json
//   node tools/sbom/make_sbom.mjs --check   write nothing; exit 1 when SBOM.json differs from what would be written
// NuGet packages (direct and transitive) come from "dotnet list package --include-transitive" and their nuspec in the
// NuGet cache (dotnet runs in the repository folder, so global.json picks the SDK); everything else from tools/sbom/components.json. The output has no time stamp or machine path, so the
// same sources give the same file.
import { execFileSync } from "node:child_process";
import { existsSync, readdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
export const ROOT = resolve(here, "..", "..");
export const SBOM_PATH = join(ROOT, "SBOM.json");

export function findProjects(dir = join(ROOT, "app")) {
  const out = [];
  for (const e of readdirSync(dir, { withFileTypes: true })) {
    if (e.isDirectory()) { if (e.name !== "bin" && e.name !== "obj") out.push(...findProjects(join(dir, e.name))); }
    else if (e.name.endsWith(".csproj")) out.push(join(dir, e.name));
  }
  return out.sort();
}

// <PackageReference Include="X" Version="Y" /> of a project file, as written
export function packageReferences(csproj) {
  const text = readFileSync(csproj, "utf8");
  const refs = [];
  for (const m of text.matchAll(/<PackageReference\b([^>]*)>/g)) {
    const inc = /\bInclude="([^"]+)"/.exec(m[1]), ver = /\bVersion="([^"]+)"/.exec(m[1]);
    if (inc) refs.push({ id: inc[1], version: ver ? ver[1] : "" });
  }
  return refs;
}

function nugetRoot() {
  if (process.env.NUGET_PACKAGES) return process.env.NUGET_PACKAGES;
  try {
    const line = execFileSync("dotnet", ["nuget", "locals", "global-packages", "--list"], { encoding: "utf8", cwd: ROOT });
    const m = /global-packages:\s*(.+)/.exec(line);
    if (m) return m[1].trim();
  } catch { /* fall back below */ }
  return join(homedir(), ".nuget", "packages");
}

// --no-restore: the .NET 10 SDK otherwise restores again first, without the release build's settings (buildSbom)
function listPackages(csproj) {
  const json = execFileSync("dotnet", ["list", csproj, "package", "--include-transitive", "--no-restore", "--format", "json"],
    { encoding: "utf8", maxBuffer: 1 << 24, cwd: ROOT });
  const data = JSON.parse(json);
  const pkgs = [];
  for (const p of data.projects ?? [])
    for (const f of p.frameworks ?? []) {
      for (const t of f.topLevelPackages ?? []) pkgs.push({ id: t.id, version: t.resolvedVersion, direct: true });
      for (const t of f.transitivePackages ?? []) pkgs.push({ id: t.id, version: t.resolvedVersion, direct: false });
    }
  return pkgs;
}

const tag = (xml, name) => { const m = new RegExp(`<${name}\\b[^>]*>([^<]*)</${name}>`).exec(xml); return m ? m[1].trim() : ""; };

function nuspecInfo(root, id, version) {
  const dir = join(root, id.toLowerCase(), version.toLowerCase());
  const nuspec = join(dir, `${id.toLowerCase()}.nuspec`);
  if (!existsSync(nuspec)) throw new Error(`${id} ${version}: no nuspec in the NuGet cache (${nuspec}); restore first`);
  const xml = readFileSync(nuspec, "utf8");
  const lic = /<license\s+type="(expression|file)"[^>]*>([^<]*)<\/license>/.exec(xml);
  const repo = /<repository\b[^>]*\burl="([^"]+)"/.exec(xml);
  const commit = /<repository\b[^>]*\bcommit="([^"]+)"/.exec(xml);
  let sha512 = "";
  const shaFile = join(dir, `${id.toLowerCase()}.${version.toLowerCase()}.nupkg.sha512`);
  if (existsSync(shaFile)) sha512 = Buffer.from(readFileSync(shaFile, "utf8").trim(), "base64").toString("hex");
  return {
    licenseExpression: lic && lic[1] === "expression" ? lic[2].trim() : "",
    licenseFile: lic && lic[1] === "file" ? lic[2].trim() : "",
    authors: tag(xml, "authors"),
    repository: repo ? repo[1] : "",
    commit: commit ? commit[1] : "",
    projectUrl: tag(xml, "projectUrl").replace(/&amp;/g, "&").replace(/\?utm_.*$/, ""),
    sha512,
  };
}

const licenseEntry = s => /\b(OR|AND|WITH)\b/.test(s) ? [{ expression: s }]
  : s.startsWith("LicenseRef-") || /^[A-Za-z0-9.+-]+$/.test(s) ? [{ license: { id: s } }] : [{ license: { name: s } }];
// CycloneDX license ids must be SPDX ids; LicenseRef-* go in "name"
const licenses = s => licenseEntry(s).map(l => l.license && l.license.id && l.license.id.startsWith("LicenseRef-")
  ? { license: { name: l.license.id } } : l);

const props = obj => Object.entries(obj).filter(([, v]) => v !== "" && v !== undefined)
  .map(([k, v]) => ({ name: `systemboost:${k}`, value: String(v) }));

const scopeOf = use => (use === "shipped" ? "required" : use === "optional-build" ? "optional" : "excluded");

export function buildSbom({ restore = true } = {}) {
  const manifest = JSON.parse(readFileSync(join(here, "components.json"), "utf8"));
  const projects = findProjects();
  // restored as build/windows/build.ps1 publishes (win-x64, self-contained, one file): the SDK then also restores the
  // packages a release build uses (Microsoft.NET.ILLink.Tasks for the single-file analysis)
  if (restore) for (const p of projects)
    execFileSync("dotnet", ["restore", p, "-r", "win-x64", "-p:SelfContained=true", "-p:PublishSingleFile=true"], { stdio: "ignore", cwd: ROOT });
  const cache = nugetRoot();

  const nuget = new Map();   // id@version -> { id, version, direct, projects }
  for (const p of projects)
    for (const pkg of listPackages(p)) {
      const key = `${pkg.id}@${pkg.version}`;
      const e = nuget.get(key) ?? { ...pkg, projects: new Set() };
      e.direct ||= pkg.direct;
      e.projects.add(relative(ROOT, p).replace(/\\/g, "/"));
      nuget.set(key, e);
    }

  const components = [];
  const missing = [];
  for (const e of nuget.values()) {
    const m = manifest.nuget[e.id];
    if (!m) { missing.push(e.id); continue; }
    const info = nuspecInfo(cache, e.id, e.version);
    const lic = m.license || info.licenseExpression || "";
    const c = {
      type: "library",
      "bom-ref": `pkg:nuget/${e.id}@${e.version}`,
      name: e.id,
      version: e.version,
      scope: scopeOf(m.use),
      purl: `pkg:nuget/${e.id}@${e.version}`,
    };
    if (info.authors) c.author = info.authors;
    if (lic) c.licenses = licenses(lic);
    else c.licenses = [{ license: { name: "No licence declared in the package metadata" } }];
    if (info.sha512) c.hashes = [{ alg: "SHA-512", content: info.sha512 }];
    const refs = [];
    if (info.repository) refs.push({ type: "vcs", url: info.repository });
    if (info.projectUrl && info.projectUrl !== info.repository) refs.push({ type: "website", url: info.projectUrl });
    if (refs.length) c.externalReferences = refs;
    c.properties = props({
      use: m.use, notice: m.notice, direct: e.direct ? "true" : "false",
      projects: [...e.projects].sort().join(" "), licenseFile: m.license ? info.licenseFile : "",
      commit: info.commit, note: m.note,
    });
    components.push(c);
  }
  if (missing.length) throw new Error(`no entry in tools/sbom/components.json "nuget" for: ${[...new Set(missing)].join(", ")}`);

  for (const o of manifest.other) {
    const ref = o.purl ?? `systemboost:${o.name}@${o.version}`;
    const c = { type: o.type, "bom-ref": ref, name: o.name, version: o.version, scope: scopeOf(o.use) };
    if (o.purl) c.purl = o.purl;
    c.licenses = licenses(o.license);
    if (o.url) c.externalReferences = [{ type: "website", url: o.url }];
    c.properties = props({ use: o.use, notice: o.notice, note: o.note });
    components.push(c);
  }
  components.sort((a, b) => a["bom-ref"].localeCompare(b["bom-ref"], "en"));

  const appProj = readFileSync(join(ROOT, "app", "SystemBoost.App", "SystemBoost.App.csproj"), "utf8");
  const appVersion = tag(appProj, "Version");
  const appRef = `systemboost:SystemBoost@${appVersion}`;
  const direct = components.filter(c => c.properties.some(p => p.name === "systemboost:direct" && p.value === "true"));
  return {
    bomFormat: "CycloneDX",
    specVersion: "1.5",
    version: 1,
    metadata: {
      tools: { components: [{ type: "application", name: "tools/sbom/make_sbom.mjs" }] },
      component: {
        type: "application", "bom-ref": appRef, name: "SystemBoost", version: appVersion,
        supplier: { name: "Riye" },
        licenses: [{ license: { name: "LicenseRef-SystemBoost-EULA (see LICENSE and the licence agreement in the app)" } }],
        externalReferences: [{ type: "vcs", url: "https://github.com/Riye-web/SystemBoost" }],
      },
      properties: props({ scope: "Windows x64 installer and portable zip; macOS build not released",
                          notices: "THIRD_PARTY_NOTICES.txt" }),
    },
    components,
    dependencies: [{ ref: appRef, dependsOn: direct.map(c => c["bom-ref"]).sort() }],
  };
}

export const serialize = sbom => JSON.stringify(sbom, null, 2) + "\n";

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const check = process.argv.includes("--check");
  const text = serialize(buildSbom());
  if (check) {
    const old = existsSync(SBOM_PATH) ? readFileSync(SBOM_PATH, "utf8").replace(/\r\n/g, "\n") : "";
    if (old !== text) { console.error("SBOM.json is out of date: run node tools/sbom/make_sbom.mjs"); process.exit(1); }
    console.log("SBOM.json is up to date");
  } else {
    writeFileSync(SBOM_PATH, text);
    console.log(`wrote SBOM.json (${JSON.parse(text).components.length} components)`);
  }
}

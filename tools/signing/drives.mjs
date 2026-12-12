// Which drives of this PC are really on USB, for owner_keys.mjs. Windows calls an external SSD a "fixed" disk and shows a
// cloud drive as one too, so the drive type says nothing: the bus of the disk under the drive letter decides. Read only.
import { execFileSync } from "node:child_process";
import { win32 } from "node:path";

// Letters with a partition have a disk and its bus; a letter without one is a cloud, network, virtual or CD drive.
const QUERY = String.raw`$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; $disks=@{}; $seen=@{}; $all=@();
Get-Disk | ForEach-Object { $disks[[string]$_.Number]=$_ };
foreach ($p in @(Get-Partition | Where-Object { [int]$_.DriveLetter -ne 0 })) { $l=[string]$p.DriveLetter; $seen[$l]=1; $k=$disks[[string]$p.DiskNumber]; $v=$null; try { $v=$p | Get-Volume } catch { };
 $all += [pscustomobject]@{ root=$l+':\'; bus=[string]$k.BusType; system=[bool]($k.IsBoot -or $k.IsSystem); name=[string]$v.FileSystemLabel; device=[string]$k.FriendlyName; size=[double]$v.Size; free=[double]$v.SizeRemaining; fs=[string]$v.FileSystem; id=[string]$k.UniqueId+' '+[string]$v.UniqueId } };
foreach ($d in [IO.DriveInfo]::GetDrives()) { if (-not $seen[$d.Name.Substring(0,1)]) { $all += [pscustomobject]@{ root=$d.Name; bus=''; type=[string]$d.DriveType } } };
[Console]::Out.Write([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -Compress -InputObject @($all)))))`;

/** Every drive letter: [{root, bus, system, name, device, size, free, fs, id}], or null when Windows did not answer. */
export function listDrives() {
  try {
    const env = Object.fromEntries(Object.entries(process.env).filter(([k]) => !/^psmodulepath$/i.test(k)));   // another PowerShell's modules
    const out = execFileSync(win32.join(process.env.SystemRoot || String.raw`C:\Windows`, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
      ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", QUERY], { encoding: "ascii", env, timeout: 60000, stdio: ["ignore", "pipe", "ignore"], windowsHide: true });
    const all = JSON.parse(Buffer.from(out, "base64").toString("utf8"));
    return Array.isArray(all) ? all.sort((a, b) => a.root < b.root ? -1 : 1) : null;
  } catch { return null; }
}

/** A drive no backup may ever go to, also not with --to: why, or "". */
export function whyNever(d) {
  if (!d) return "이 PC에 연결된 디스크가 아니에요";
  if (d.system) return "Windows가 들어 있는 디스크예요";
  if (d.bus === "" && d.type === "CDRom") return "CD/DVD 드라이브예요";
  if (d.bus === "" && d.type === "Network") return "네트워크 드라이브예요";
  if (d.bus === "" || /virtual/i.test(d.bus)) return "구글 드라이브 같은 클라우드이거나 가상 드라이브예요";
  return "";
}
/** Why a drive is not in the list of USB drives, or "". */
export function whyNotUsb(d) {
  const never = whyNever(d);
  if (never) return never;
  if (d.bus !== "USB") return /^(NVMe|SATA|RAID|ATA|SAS|SCSI)$/i.test(d.bus) ? "PC 안에 들어 있는 디스크예요" : "USB로 연결된 장치가 아니에요";
  return d.fs ? "" : "USB지만 잠겨 있거나 포맷되지 않아서 지금은 쓸 수 없어요";
}

/** Sizes as Explorer shows them. */
const size = n => n >= 2 ** 40 ? (n / 2 ** 40).toFixed(1) + "TB" : n >= 2 ** 30 ? (n / 2 ** 30).toFixed(n < 10 * 2 ** 30 ? 1 : 0) + "GB" : Math.floor(n / 2 ** 20) + "MB";
const plain = s => String(s || "").replace(/\p{C}/gu, "").trim();   // a volume name is whatever somebody typed
export const letter = d => d.root.replace(/\\$/, "");
export const describe = d => `${letter(d)}  ${plain(d.name) || "(이름 없음)"}${plain(d.device) ? ` [${plain(d.device)}]` : ""}  전체 ${size(d.size)}, 남은 공간 ${size(d.free)}`;

// The two cloud folders a backup may go to without a USB drive, from where their own programs say they are: OneDrive's
// accounts in the registry, and the Google Drive letter (its volume name, while Drive for desktop is installed) with its
// "My Drive" folder. Nothing else that syncs is offered.
const CLOUDS = String.raw`$ErrorActionPreference='SilentlyContinue'; $all=@();
foreach ($a in @(Get-ChildItem 'HKCU:\Software\Microsoft\OneDrive\Accounts')) { $f=[string](Get-ItemProperty $a.PSPath).UserFolder; if ($f -and (Test-Path -LiteralPath $f -PathType Container)) { $all += [pscustomobject]@{ kind='onedrive'; folder=$f; business=($a.PSChildName -like 'Business*') } } };
if (Test-Path 'HKCU:\Software\Google\DriveFS') { foreach ($d in [IO.DriveInfo]::GetDrives()) { if ($d.IsReady -and $d.VolumeLabel -eq 'Google Drive') { foreach ($n in @('My Drive', '내 드라이브')) { $f=Join-Path $d.Name $n; if (Test-Path -LiteralPath $f -PathType Container) { $all += [pscustomobject]@{ kind='gdrive'; folder=$f } } } } } };
[Console]::Out.Write([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -Compress -InputObject @($all)))))`;

/** [{kind: "onedrive" | "gdrive", folder, label}] of this Windows user; [] when there are none or Windows did not answer. */
export function listClouds() {
  try {
    const env = Object.fromEntries(Object.entries(process.env).filter(([k]) => !/^psmodulepath$/i.test(k)));
    const out = execFileSync(win32.join(process.env.SystemRoot || String.raw`C:\Windows`, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"),
      ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", CLOUDS], { encoding: "ascii", env, timeout: 60000, stdio: ["ignore", "pipe", "ignore"], windowsHide: true });
    const all = JSON.parse(Buffer.from(out, "base64").toString("utf8"));
    return (Array.isArray(all) ? all : []).filter(c => c && typeof c.folder === "string" && /^[A-Za-z]:\\/.test(c.folder))
      .map(c => ({ kind: c.kind, folder: c.folder, label: c.kind === "gdrive" ? "구글 드라이브" : c.business ? "OneDrive(회사)" : "OneDrive" }));
  } catch { return []; }
}

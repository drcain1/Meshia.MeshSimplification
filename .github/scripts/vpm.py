"""Build a fork-only package and VPM listing using the Python standard library."""
import argparse
import hashlib
import html
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import urllib.parse
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[2]
UPSTREAM = "com.ramtype0.meshia.mesh-simplification"
SEMVER = re.compile(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\Z")


def config():
    return json.loads((ROOT / ".github/vpm.json").read_text(encoding="utf-8"))


def validate(manifest, settings, allow_legacy=False):
    allowed_ids = {settings["packageId"]}
    if allow_legacy and settings.get("legacyPackageId"):
        allowed_ids.add(settings["legacyPackageId"])
    if manifest["name"] not in allowed_ids or manifest["name"] == UPSTREAM:
        raise ValueError("Package identity must belong to this fork")
    match = SEMVER.fullmatch(manifest["version"])
    if not match:
        raise ValueError("Invalid semantic version")
    for identifier in (match.group(4) or "").split("."):
        if identifier.isdigit() and len(identifier) > 1 and identifier.startswith("0"):
            raise ValueError("Prerelease numeric identifiers cannot have leading zeroes")
    is_legacy_package = allow_legacy and manifest["name"] == settings.get("legacyPackageId")
    if is_legacy_package:
        if UPSTREAM not in manifest.get("legacyPackages", []):
            raise ValueError("Legacy fork releases require upstream replacement declaration")
    else:
        legacy_entries = set(manifest.get("legacyPackages", []))
        forbidden = {UPSTREAM}
        if settings.get("legacyPackageId"):
            forbidden.add(settings["legacyPackageId"])
        if legacy_entries & forbidden:
            raise ValueError("Independent Meshia Kai package must not declare upstream or legacy Meshia Kai in legacyPackages")
    if UPSTREAM in manifest.get("vpmDependencies", {}):
        raise ValueError("The fork cannot depend on upstream Meshia")
    if "zipSHA256" in manifest:
        raise ValueError("ZIP checksum belongs in the listing, not package.json")
    if "url" in manifest:
        raise ValueError("Package download URL belongs in the listing, not package.json")
    if manifest.get("license") != "GPL-2.0-or-later":
        raise ValueError("Fork distribution must declare its selected GPL license")


def require_distribution_ready(settings):
    if settings.get("distributionReady") is not True:
        raise ValueError("Public distribution is disabled: complete docs/FORK_DISTRIBUTION.md release prerequisites first")


def _tracked_and_untracked_names():
    output = subprocess.check_output(
        ["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"], cwd=ROOT
    ).decode("utf-8")
    return set(output.split("\0")) - {""}


def package_paths(names=None):
    # Include uncommitted package changes for local review, but never ignored fixtures.
    if names is None:
        names = _tracked_and_untracked_names()
    roots = {"Runtime", "Editor", "Ndmf"}
    files = {"package.json", "README.md", "LICENSE.md", "BLENDER_PORT_NOTICE.md",
             "docs/FORK_DISTRIBUTION.md"}
    for name in names:
        path = Path(name)
        if path.parts[0] in roots and "Tests" not in path.parts and path.name != "Tests.meta":
            files.add(name)
        if path.parts[0] == "Licenses":
            files.add(name)
    for name in list(files) + list(roots) + ["docs", "Licenses"]:
        if name + ".meta" in names:
            files.add(name + ".meta")
    return sorted(name for name in files if (ROOT / name).is_file())


def source_paths(names=None):
    if names is None:
        names = _tracked_and_untracked_names()
    roots = {"Runtime", "Editor", "Ndmf", "docs", "Licenses", ".github", ".docfx"}
    return sorted({name for name in names if name and (ROOT / name).is_file()
                   and (Path(name).parts[0] in roots or "/" not in name)
                   and not any(part in {"_site", "__pycache__"} for part in Path(name).parts)
                   and Path(name).name not in {"AGENTS.md", "AGENTS.md.meta"}})


def pack(out):
    settings = config()
    manifest = json.loads((ROOT / "package.json").read_text(encoding="utf-8"))
    validate(manifest, settings)
    out.mkdir(parents=True, exist_ok=True)
    target = out / f'{manifest["name"]}-{manifest["version"]}.zip'
    names = _tracked_and_untracked_names()
    paths = package_paths(names)
    sources = source_paths(names)
    validate_source_paths(paths + sources)
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as archive:
        for name in paths:
            archive.write(ROOT / name, name)
    print(target)
    source_target = out / f'{manifest["name"]}-{manifest["version"]}-source.zip'
    paths = sources
    provenance = {
        "package": manifest["name"], "version": manifest["version"],
        "referenceCommit": subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT).decode().strip(),
        "workingTreeModified": bool(subprocess.check_output(["git", "status", "--porcelain"], cwd=ROOT)),
        "packageZipSHA256": hashlib.sha256(target.read_bytes()).hexdigest(),
        "sourceSHA256": {name: hashlib.sha256((ROOT / name).read_bytes()).hexdigest() for name in paths}
    }
    with zipfile.ZipFile(source_target, "w", zipfile.ZIP_DEFLATED) as archive:
        for name in paths:
            archive.write(ROOT / name, name)
        archive.writestr("SOURCE_PROVENANCE.json", json.dumps(provenance, indent=2) + "\n")
    print(source_target)


def validate_source_paths(paths):
    """Keep private fixtures, compiled payloads, and retired baking features out of either archive."""
    forbidden_suffixes = {".fbx", ".blend", ".unity", ".prefab", ".anim", ".pem", ".key"}
    compiled_suffixes = {".dll", ".exe", ".so", ".dylib", ".a", ".lib"}
    for name in paths:
        path = Path(name)
        asset_name = name.removesuffix(".meta")
        asset_suffix = Path(asset_name).suffix.lower()
        if asset_suffix in compiled_suffixes:
            raise ValueError(f"This release workflow supports source-only distribution; compiled artifacts are forbidden: {name}")
        if asset_suffix in forbidden_suffixes or path.name.startswith(".env"):
            raise ValueError(f"Private fixture or credential file is not release content: {name}")
        if "FaQemBaking" in path.parts or path.name.startswith(("FaQemAtlas", "FaQemPersistentBake", "MeshiaPersistentBake")):
            raise ValueError(f"Retired texture-baking implementation is not release content: {name}")
        if name.startswith("docs/") and name not in {"docs/FORK_DISTRIBUTION.md", "docs/FORK_DISTRIBUTION.md.meta"}:
            raise ValueError(f"Private investigation reports are not release content: {name}")


def download(url, token=None):
    headers = {"User-Agent": "meshia-fork-vpm-builder"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(url, headers=headers)
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read()


def releases(settings):
    page = 1
    while True:
        url = f'https://api.github.com/repos/{settings["repository"]}/releases?per_page=100&page={page}'
        batch = json.loads(download(url, os.environ.get("GH_TOKEN")))
        yield from batch
        if len(batch) < 100:
            break
        page += 1


# Historical prereleases of the independent io.github.drcain1.meshia-kai package published
# before switching to the meshia-kai-v tag prefix in 1.4.0-beta.3.
HISTORICAL_LEGACY_PREFIX_VERSIONS = frozenset({"1.4.0-beta.1", "1.4.0-beta.2"})


def allowed_tag_prefixes(settings, is_legacy_package=False, version=None):
    legacy_prefixes = tuple(settings.get("legacyTagPrefixes", ("fork-v",)))
    if is_legacy_package:
        return legacy_prefixes
    primary = settings.get("tagPrefix", "fork-v")
    if version is not None and version not in HISTORICAL_LEGACY_PREFIX_VERSIONS:
        return (primary,)
    prefixes = [primary]
    for prefix in legacy_prefixes:
        if prefix not in prefixes:
            prefixes.append(prefix)
    return tuple(prefixes)


def add_release(listing, release, settings, fetch=download):
    if release["draft"]:
        return
    prefixes = [settings["packageId"] + "-"]
    if settings.get("legacyPackageId"):
        prefixes.append(settings["legacyPackageId"] + "-")
    candidates = [asset for asset in release["assets"]
                  if any(asset["name"].startswith(p) for p in prefixes) and asset["name"].endswith(".zip")
                  and not asset["name"].endswith("-source.zip")]
    if not candidates:
        return  # Inherited upstream tags/releases must never enter this feed.
    if len(candidates) != 1:
        raise ValueError("Release must have exactly one fork package ZIP")
    require_distribution_ready(settings)
    asset = candidates[0]
    matched_prefix = next(p for p in prefixes if asset["name"].startswith(p))
    url = asset["browser_download_url"]
    allowed = f'https://github.com/{settings["repository"]}/releases/download/'
    if not url.startswith(allowed):
        raise ValueError("Package must be an asset in the fork repository")
    data = fetch(url, os.environ.get("GH_TOKEN")) if fetch is download else fetch(url)
    import io
    with zipfile.ZipFile(io.BytesIO(data)) as archive:
        manifest = json.loads(archive.read("package.json"))
    validate(manifest, settings, allow_legacy=True)
    if manifest["name"] + "-" != matched_prefix:
        raise ValueError("Package archive name must match package.json identity")
    version = manifest["version"]
    source_name = matched_prefix + version + "-source.zip"
    source_assets = [item for item in release["assets"] if item["name"] == source_name]
    if len(source_assets) != 1 or not source_assets[0].get("browser_download_url", "").startswith(allowed):
        raise ValueError("Release must provide the matching fork source archive")
    is_legacy_package = manifest["name"] == settings.get("legacyPackageId")
    expected_tags = {
        prefix + version
        for prefix in allowed_tag_prefixes(settings, is_legacy_package=is_legacy_package, version=version)
    }
    if release["tag_name"] not in expected_tags or asset["name"] != matched_prefix + version + ".zip":
        raise ValueError("Release tag, ZIP name, and package version must match")
    if bool(release["prerelease"]) != bool(SEMVER.fullmatch(version).group(4)):
        raise ValueError("Release prerelease flag must match package version")
    versions = listing["packages"].setdefault(manifest["name"], {"versions": {}})["versions"]
    if version in versions:
        raise ValueError("Duplicate package version")
    versions[version] = {**manifest, "url": url, "zipSHA256": hashlib.sha256(data).hexdigest()}


def _latest_stable_version(listing):
    best = None
    best_key = None
    for package in listing["packages"].values():
        for version in package.get("versions", {}):
            match = SEMVER.fullmatch(version)
            if not match or match.group(4):
                continue
            key = (int(match.group(1)), int(match.group(2)), int(match.group(3)))
            if best_key is None or key > best_key:
                best_key = key
                best = version
    return best


def build_listing(out, empty=False):
    settings = config()
    listing = {key: settings[key] for key in ("name", "id", "author", "url")}
    listing["packages"] = {}
    if not empty:
        for release in releases(settings):
            add_release(listing, release, settings)
    out.mkdir(parents=True, exist_ok=True)
    logo_src = ROOT / ".github/images/meshia-kai-logo-dark.png"
    if logo_src.is_file():
        shutil.copy2(logo_src, out / "meshia-kai-logo-dark.png")
    (out / "index.json").write_text(json.dumps(listing, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    link = "vcc://vpm/addRepo?url=" + urllib.parse.quote(settings["url"], safe="")
    repo_url = f'https://github.com/{settings["repository"]}'
    count = sum(len(package["versions"]) for package in listing["packages"].values())
    latest_stable = _latest_stable_version(listing)
    if count and latest_stable:
        status_en = f"Latest stable: v{latest_stable} · {count} versions"
        status_ja = f"最新安定版: v{latest_stable} · 全 {count} バージョン"
    elif count:
        status_en = f"{count} versions available"
        status_ja = f"全 {count} バージョンを公開中"
    else:
        status_en = "No installable releases are available yet."
        status_ja = "インストール可能なリリースはまだ公開されていません。"
    title_escaped = html.escape(settings["name"])
    repo_escaped = html.escape(repo_url)
    feed_escaped = html.escape(settings["url"])
    vcc_escaped = html.escape(link)
    page = f'''<!doctype html>
<html lang="en">
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>{title_escaped}</title>
<link rel="icon" type="image/svg+xml" href="../images/logo.svg">
<style>
:root{{
  color-scheme:dark;
  --indigo:#6363F7;
  --purple:#4B3AA1;
  --coral:#FF5454;
  --orange:#FF9354;
  --amber:#FFC859;
  --bg:#131126;
  --surface:#1c1938;
  --surface-2:#25214a;
  --border:#39316b;
  --text:#f4f3fc;
  --muted:#bcb7dc;
  --link:#a6a6ff;
  --warn-bg:rgba(255,84,84,.10);
  --warn-border:rgba(255,147,84,.45);
}}
*{{box-sizing:border-box}}
body{{
  margin:0;
  font:16px/1.65 system-ui,-apple-system,"Segoe UI","Hiragino Sans","Yu Gothic UI",sans-serif;
  background:
    radial-gradient(640px 320px at 15% -60px,rgba(99,99,247,.22),transparent 70%),
    radial-gradient(560px 280px at 85% -40px,rgba(255,84,84,.15),transparent 70%),
    var(--bg);
  color:var(--text);
}}
body::before{{
  content:"";display:block;height:4px;width:100%;
  background:linear-gradient(90deg,var(--indigo),var(--purple),var(--coral),var(--orange),var(--amber));
}}
main{{max-width:900px;margin:0 auto;padding:38px 22px 56px}}
a{{color:var(--link);text-decoration-thickness:1px;text-underline-offset:3px}}
a:hover{{color:var(--amber)}}
strong{{color:#ffffff}}
.hero{{display:flex;align-items:center;justify-content:space-between;gap:16px;flex-wrap:wrap;margin-bottom:22px}}
.brand{{display:flex;flex-direction:column;align-items:flex-start;gap:8px;text-decoration:none;color:var(--text);flex:1 1 360px;min-width:0}}
.brand:hover h1{{color:var(--amber)}}
.brand:hover .brand-lockup{{filter:brightness(1.06)}}
.brand-lockup{{height:58px;width:auto;max-width:100%;display:block;transition:filter .15s}}
.brand h1{{display:inline;margin:0;font-size:inherit;font-weight:700;color:#fff;letter-spacing:0;transition:color .15s}}
.subtitle{{margin:0;font-size:14px;color:var(--muted);line-height:1.55}}
.gh-pill{{
  display:inline-flex;align-items:center;gap:8px;padding:8px 14px;
  border-radius:999px;background:var(--surface);border:1px solid var(--purple);
  color:var(--text);text-decoration:none;font-size:14px;font-weight:600;
  transition:border-color .15s,background .15s;
}}
.gh-pill:hover{{border-color:var(--amber);background:var(--surface-2);color:#fff}}
.gh-pill svg{{width:17px;height:17px;fill:currentColor}}
.card{{background:var(--surface);border:1px solid var(--border);border-radius:14px;padding:22px 24px;margin-bottom:18px}}
.cta-card{{border-color:rgba(99,99,247,.52);background:linear-gradient(135deg,rgba(99,99,247,.12),rgba(75,58,161,.08) 45%,rgba(255,147,84,.06)),var(--surface)}}
.cta-row{{display:flex;align-items:center;justify-content:space-between;gap:14px;flex-wrap:wrap;margin-bottom:14px}}
.btn-primary{{
  display:inline-flex;align-items:center;gap:9px;padding:12px 20px;border-radius:10px;
  background:linear-gradient(135deg,var(--indigo),var(--purple));color:#fff;text-decoration:none;font-weight:700;font-size:15px;
  box-shadow:0 6px 20px rgba(99,99,247,.36);transition:filter .15s,transform .12s;
}}
.btn-primary:hover{{filter:brightness(1.12);color:#fff;transform:translateY(-1px)}}
.btn-primary svg{{width:18px;height:18px;flex:none}}
.status-pill{{
  display:inline-flex;align-items:center;gap:8px;padding:6px 12px;border-radius:999px;
  background:rgba(255,200,89,.12);border:1px solid rgba(255,200,89,.45);color:var(--amber);font-size:13px;font-weight:600;
}}
.status-dot{{width:8px;height:8px;border-radius:50%;background:var(--amber);box-shadow:0 0 8px rgba(255,200,89,.7)}}
.url-box{{display:flex;align-items:center;gap:10px;background:var(--bg);border:1px solid var(--border);border-radius:10px;padding:10px 12px;margin-top:8px}}
.url-box code{{flex:1;font-size:13.5px;color:#e0deff;overflow-wrap:anywhere;user-select:all}}
.copy-btn{{
  font:600 13px/1 system-ui,sans-serif;color:var(--text);background:var(--surface-2);
  border:1px solid var(--purple);border-radius:7px;padding:8px 12px;cursor:pointer;flex:none;
}}
.copy-btn:hover{{border-color:var(--orange);color:var(--amber)}}
.features{{display:grid;grid-template-columns:repeat(3,1fr);gap:14px;margin-bottom:18px}}
.feat{{background:var(--surface);border:1px solid var(--border);border-radius:14px;padding:18px;display:flex;flex-direction:column;gap:10px}}
.feat-art{{height:76px;border-radius:10px;background:var(--bg);border:1px solid #2b2452;display:grid;place-items:center;padding:8px}}
.feat-art svg{{width:100%;height:100%;max-width:210px}}
.feat h2{{margin:0;font-size:15.5px;line-height:1.35}}
.feat p{{margin:0;font-size:13.5px;color:var(--muted);line-height:1.55}}
.bilingual p{{margin:0 0 12px;color:#dcd9f0}}
.bilingual p:last-child{{margin-bottom:0}}
.ja{{color:var(--muted);font-size:14.5px}}
.section-title{{margin:0 0 10px;font-size:16.5px;display:flex;align-items:center;gap:8px}}
.notice{{background:var(--warn-bg);border:1px solid var(--warn-border);border-radius:12px;padding:14px 16px;margin-top:14px;font-size:14px}}
.notice strong{{color:var(--orange)}}
.notice p{{margin:0 0 6px;color:#ffe6db}}
.notice p:last-child{{margin-bottom:0;color:#ebd0c5}}
.deps-list{{display:grid;grid-template-columns:1fr 1fr;gap:12px;margin-top:14px}}
.dep-item{{background:var(--bg);border:1px solid var(--border);border-radius:10px;padding:12px 14px;font-size:14px}}
.dep-item a{{font-weight:600}}
.dep-item span{{display:block;color:var(--muted);font-size:13px;margin-top:2px}}
.steps-grid{{display:grid;grid-template-columns:1fr 1fr;gap:14px;margin-top:14px}}
.steps-box{{background:var(--bg);border:1px solid var(--border);border-radius:10px;padding:14px 16px}}
.steps-box h3{{margin:0 0 8px;font-size:14px;color:var(--amber);letter-spacing:.01em}}
.steps-box ol{{margin:0;padding-left:20px;font-size:13.5px;color:#dcd9f0;line-height:1.6}}
.steps-box.ja ol{{color:var(--muted)}}
.steps-box li{{margin-bottom:7px}}
.steps-box li:last-child{{margin-bottom:0}}
.steps-box code{{font-size:12.5px;background:var(--surface);border:1px solid var(--border);border-radius:5px;padding:1px 5px;color:#e0deff;overflow-wrap:anywhere}}
.compare-card{{display:flex;align-items:center;gap:18px;text-decoration:none;color:var(--text);transition:border-color .15s,background .15s}}
.compare-card:hover{{border-color:var(--orange);background:var(--surface-2);color:var(--text)}}
.compare-icon{{width:64px;height:52px;flex:none;border-radius:10px;background:var(--bg);border:1px solid var(--border);display:grid;place-items:center;padding:6px}}
.compare-card h2{{margin:0 0 4px;font-size:16px;color:var(--amber)}}
.compare-card p{{margin:0;font-size:14px;color:var(--muted)}}
footer{{display:flex;flex-wrap:wrap;gap:10px 18px;font-size:14px;color:var(--muted);padding-top:10px;border-top:1px solid var(--border)}}
@media(max-width:740px){{
  .features,.deps-list,.steps-grid{{grid-template-columns:1fr}}
  main{{padding:26px 16px 42px}}
  .compare-card{{flex-direction:column;align-items:flex-start}}
}}
</style>
<main>
<header class="hero">
  <a class="brand" href="{repo_escaped}" title="View repository on GitHub">
    <img class="brand-lockup" src="meshia-kai-logo-dark.png" alt="Meshia Kai (Meshia 改)" width="642" height="184">
    <div class="subtitle"><h1>{title_escaped}</h1> — Independent fork of Meshia by Ram.Type-0, maintained by DrCain<br><span lang="ja">Meshia 改 — Ram.Type-0 氏による Meshia の独立フォーク（DrCain メンテ）</span></div>
  </a>
  <a class="gh-pill" href="{repo_escaped}">
    <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27.68 0 1.36.09 2 .27 1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.013 8.013 0 0 0 16 8c0-4.42-3.58-8-8-8Z"/></svg>
    GitHub ↗
  </a>
</header>

<section class="card cta-card">
  <div class="cta-row">
    <a class="btn-primary" href="{vcc_escaped}">
      <svg viewBox="0 0 20 20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M10 4v12M4 10h12"/></svg>
      Add repository to VCC or ALCOM / VCC・ALCOMに追加
    </a>
    <span class="status-pill"><span class="status-dot" aria-hidden="true"></span>{html.escape(status_en)}</span>
  </div>
  <p class="ja" lang="ja" style="margin:0 0 8px">{html.escape(status_ja)} — URL を直接貼り付けて追加することもできます：</p>
  <div class="url-box">
    <code id="vpm-url">{feed_escaped}</code>
    <button class="copy-btn" type="button" id="copy-url">Copy / コピー</button>
  </div>
  <div class="notice">
    <p><strong>Side-by-side &amp; migration:</strong> <code>io.github.drcain1.meshia-kai</code> uses independent namespaces and Unity GUIDs, so it installs cleanly alongside original Meshia (<code>com.ramtype0.meshia.mesh-simplification</code>) and legacy Meshia Kai 1.0–1.3.x (<code>io.github.drcain1.meshia.mesh-simplification</code>). Enable prerelease packages to see beta versions. <a href="#uninstall">Migration &amp; uninstall guide ↓</a></p>
    <p lang="ja"><strong>共存と移行について：</strong><code>io.github.drcain1.meshia-kai</code> は独立した名前空間と Unity GUID を使用しているため、元の Meshia（<code>com.ramtype0.meshia.mesh-simplification</code>）や旧 Meshia 改 1.0–1.3.x（<code>io.github.drcain1.meshia.mesh-simplification</code>）と同一プロジェクトに共存できます。ベータ版を表示するにはプレリリースを有効にしてください。<a href="#uninstall">移行・アンインストール手順 ↓</a></p>
  </div>
</section>

<section class="features" aria-label="Key features">
  <div class="feat">
    <div class="feat-art" aria-hidden="true">
      <svg viewBox="0 0 210 64" fill="none" xmlns="http://www.w3.org/2000/svg">
        <g stroke="#5a4db8" stroke-width="1.2">
          <polygon points="14,52 30,14 48,52"/><polygon points="30,14 48,52 64,16"/>
          <polygon points="48,52 64,16 80,50"/><line x1="22" y1="33" x2="72" y2="33"/>
          <line x1="30" y1="14" x2="56" y2="33"/><line x1="48" y1="52" x2="39" y2="33"/>
        </g>
        <path d="M94 32h22m-6-6 6 6-6 6" stroke="#FF9354" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
        <g stroke="#6363F7" stroke-width="1.7">
          <polygon points="130,52 154,14 196,50" fill="rgba(99,99,247,.16)"/>
          <line x1="154" y1="14" x2="162" y2="51"/>
        </g>
        <path d="M136 42c12-10 22 4 34-8 6-6 12-4 18 2" stroke="#FFC859" stroke-width="2.2" stroke-linecap="round"/>
      </svg>
    </div>
    <h2>FA-QEM &amp; Texture Preservation<br><span class="ja" lang="ja">テクスチャ維持の軽量化</span></h2>
    <p>Simplifies geometry while preserving UV patterns, materials, and double-walled cloth.<br><span lang="ja">UV・マテリアルや薄肉の両面衣装を保ちながら軽量化。</span></p>
  </div>
  <div class="feat">
    <div class="feat-art" aria-hidden="true">
      <svg viewBox="0 0 210 64" fill="none" xmlns="http://www.w3.org/2000/svg">
        <path d="M62 8 54 56h102L148 8Z" fill="rgba(99,99,247,.10)" stroke="#5a4db8" stroke-width="1.4"/>
        <path d="M58 24h94l2 16H56Z" fill="rgba(255,84,84,.24)" stroke="#FF5454" stroke-width="1.8"/>
        <g stroke="#FF9354" stroke-width="1.05" opacity=".9">
          <line x1="76" y1="24" x2="74" y2="40"/><line x1="94" y1="24" x2="94" y2="40"/>
          <line x1="112" y1="24" x2="112" y2="40"/><line x1="130" y1="24" x2="132" y2="40"/>
          <line x1="58" y1="24" x2="74" y2="40"/><line x1="76" y1="24" x2="94" y2="40"/>
          <line x1="94" y1="24" x2="112" y2="40"/><line x1="112" y1="24" x2="132" y2="40"/>
        </g>
        <g stroke="#5a4db8" stroke-width="1.1">
          <line x1="62" y1="8" x2="105" y2="24"/><line x1="148" y1="8" x2="105" y2="24"/>
          <line x1="54" y1="56" x2="105" y2="40"/><line x1="156" y1="56" x2="105" y2="40"/>
        </g>
      </svg>
    </div>
    <h2>Protected Areas<br><span class="ja" lang="ja">保護する領域</span></h2>
    <p>Lock BlendShape, Material slot, Bone weight, or painted mask regions while reducing everything else.<br><span lang="ja">ブレンドシェイプ・マテリアル・ボーンウェイト・ペイント範囲だけ固定。</span></p>
  </div>
  <div class="feat">
    <div class="feat-art" aria-hidden="true">
      <svg viewBox="0 0 210 64" fill="none" xmlns="http://www.w3.org/2000/svg">
        <defs><linearGradient id="mbar" x1="0" y1="0" x2="1" y2="0"><stop offset="0%" stop-color="#6363F7"/><stop offset="60%" stop-color="#FF9354"/><stop offset="100%" stop-color="#FFC859"/></linearGradient></defs>
        <rect x="20" y="16" width="170" height="12" rx="6" fill="#1e1a3d" stroke="#4B3AA1"/>
        <rect x="20" y="16" width="138" height="12" rx="6" fill="url(#mbar)"/>
        <line x1="162" y1="10" x2="162" y2="34" stroke="#FF5454" stroke-width="2" stroke-dasharray="3 2"/>
        <text x="166" y="15" fill="#FFC859" font-size="10" font-weight="700" font-family="system-ui,sans-serif">70k</text>
        <line x1="24" y1="46" x2="186" y2="46" stroke="#39316b" stroke-width="3" stroke-linecap="round"/>
        <line x1="24" y1="46" x2="122" y2="46" stroke="#FF9354" stroke-width="3" stroke-linecap="round"/>
        <circle cx="122" cy="46" r="6" fill="#f4f3fc" stroke="#6363F7" stroke-width="2.5"/>
      </svg>
    </div>
    <h2>NDMF Budget Fitting<br><span class="ja" lang="ja">NDMF 実測バジェット調整</span></h2>
    <p>Fits your avatar triangle target using real NDMF build measurements and replay caching.<br><span lang="ja">NDMF ビルド実測値とキャッシュで目標三角形数へ自動調整。</span></p>
  </div>
</section>

<section class="card bilingual">
  <h2 class="section-title">About Meshia Kai / <span lang="ja">Meshia 改について</span></h2>
  <p>The main additions in Meshia Kai are <strong>FA-QEM</strong> (the default),
  <strong>Blender Decimate</strong>, <strong>UV Loop Dissolve</strong>,
  <strong>hair-strand, facial blendshape, pose-aware joint, and layer-clipping protection</strong>,
  <strong>safe face &amp; mixed-<code>Body</code> mesh decimation</strong>,
  <strong>per-mesh shape, deformation, and protected-area masks</strong>
  (painted texture, BlendShape, material slots, and bone weights), and
  <strong>automatic triangle-count adjustment based on actual NDMF build measurements</strong>.
  Reduce avatar polygon counts while keeping existing textures and materials,
  and fit your triangle budget while respecting each mesh's chosen protections.</p>
  <p class="ja" lang="ja">Meshia 改の主な追加機能は、<strong>FA-QEM</strong>（標準）、
  <strong>Blender デシメート</strong>、<strong>UV Loop Dissolve</strong>、
  <strong>髪の毛束保護・表情ブレンドシェイプ保護・ポーズ考慮の関節軽量化・重ね着貫通防止</strong>、
  <strong>顔・複合 <code>Body</code> メッシュの安全な軽量化</strong>、
  <strong>メッシュごとの形状・ボーン変形・保護する領域</strong>（ペイントテクスチャ・ブレンドシェイプ・マテリアルスロット・ボーンウェイト）、
  <strong>NDMF ビルドの実測値に基づく三角形数の自動調整</strong>です。
  既存のテクスチャとマテリアルを維持しながらアバターを軽量化し、
  各メッシュで選択した保護を維持しながら目標三角形数に近づくよう配分を調整します。</p>
  <p style="margin-bottom:0;font-size:14px;color:var(--muted)">FA-QEM paper / <span lang="ja">FA-QEM の参考論文</span>:
  <a href="https://arxiv.org/html/2605.14029v1">Fast and Robust Mesh Simplification for Generated and Real-World 3D Assets</a> (arXiv).</p>
</section>

<section class="card bilingual">
  <h2 class="section-title">Required &amp; avatar dependencies / <span lang="ja">依存リポジトリ</span></h2>
  <p>Add <a href="https://vpm.anatawa12.com/vpm.json">anatawa12's repository</a> for the localization dependency.
  For avatar integration, install NDMF and Modular Avatar from <a href="https://vpm.nadena.dev/vpm.json">nadena's repository</a>.</p>
  <p class="ja" lang="ja">ローカライズ用の依存パッケージとして <a href="https://vpm.anatawa12.com/vpm.json">anatawa12 氏のリポジトリ</a> を追加してください。
  アバター向け機能を使用する場合は、<a href="https://vpm.nadena.dev/vpm.json">nadena 氏のリポジトリ</a> から NDMF と Modular Avatar をインストールしてください。</p>
  <div class="deps-list">
    <div class="dep-item">
      <a href="vcc://vpm/addRepo?url=https%3A%2F%2Fvpm.anatawa12.com%2Fvpm.json">Add anatawa12's repo to VCC/ALCOM</a>
      <span>Custom Localization for Editor Extension（ローカライズ用） · <a href="https://vpm.anatawa12.com/vpm.json">vpm.json</a></span>
    </div>
    <div class="dep-item">
      <a href="vcc://vpm/addRepo?url=https%3A%2F%2Fvpm.nadena.dev%2Fvpm.json">Add nadena's repo to VCC/ALCOM</a>
      <span>NDMF &amp; Modular Avatar（アバター統合用） · <a href="https://vpm.nadena.dev/vpm.json">vpm.json</a></span>
    </div>
  </div>
</section>

<section class="card bilingual" id="uninstall">
  <h2 class="section-title">Migrating from original Meshia or 1.3.x &amp; uninstalling / <span lang="ja">元の Meshia・1.3.x からの移行とアンインストール</span></h2>
  <p><strong>Coexistence:</strong> <code>io.github.drcain1.meshia-kai</code> uses its own C# namespaces, assemblies, and Unity GUIDs, so it can stay installed alongside Ram.Type-0's original Meshia or legacy Meshia Kai 1.0–1.3.x while you migrate settings. Do not leave both old and new simplifier components enabled on the same avatar at build time.</p>
  <p class="ja" lang="ja"><strong>元の Meshia / 旧版との共存について：</strong><code>io.github.drcain1.meshia-kai</code> は独自の C# 名前空間・アセンブリ・Unity GUID を持つため、設定の移行中に Ram.Type-0 氏の本家 Meshia や旧 Meshia 改 1.0–1.3.x と共存できます。ただしビルド時に同一アバターへ新旧両方のコンポーネントを有効なまま残さないでください。</p>
  <div class="steps-grid">
    <div class="steps-box">
      <h3>English</h3>
      <ol>
        <li><strong>Install Meshia Kai (<code>io.github.drcain1.meshia-kai</code>)</strong> in VCC or ALCOM — or, if you already use legacy Meshia Kai 1.0–1.3.8, simply update it to <strong>1.3.9 (Compatibility Bridge)</strong> to automatically install <code>io.github.drcain1.meshia-kai</code> side-by-side alongside <code>com.ramtype0.meshia.mesh-simplification</code> or legacy <code>io.github.drcain1.meshia.mesh-simplification</code>.</li>
        <li><strong>Open Unity</strong> and select your avatar or component. Click <strong>Migrate to Meshia Kai</strong> in the Inspector header (or run <code>Tools &gt; Meshia Kai &gt; Migrate old settings (selected hierarchy)</code>).</li>
        <li><strong>Verify your migrated settings</strong> and NDMF preview/build, and save your scene. Keeping the old package / 1.3.x compatibility bridge installed is safe for other scenes and prefabs (removing it later is optional).</li>
        <li>To uninstall Meshia Kai at any time, close Unity and remove <code>io.github.drcain1.meshia-kai</code> in VCC or ALCOM. Because Meshia Kai is non-destructive (NDMF), your original avatar meshes remain untouched.</li>
      </ol>
    </div>
    <div class="steps-box ja" lang="ja">
      <h3>日本語</h3>
      <ol>
        <li>VCC・ALCOM から <strong>Meshia Kai（<code>io.github.drcain1.meshia-kai</code>）</strong> を導入します（旧 Meshia 改 1.0–1.3.8 をお使いの場合は、旧パッケージを <strong>1.3.9 互換ブリッジ</strong> へ更新するだけでも <code>io.github.drcain1.meshia-kai</code> が自動で共存導入されます。元の <code>com.ramtype0.meshia.mesh-simplification</code> や旧 <code>io.github.drcain1.meshia.mesh-simplification</code> は入れたままで問題ありません）。</li>
        <li><strong>Unity を開き</strong>、対象のアバターまたはコンポーネントを選択して、Inspector 上部の <strong>Migrate to Meshia Kai</strong> ボタン（または <code>Tools &gt; Meshia Kai &gt; Migrate old settings (selected hierarchy)</code>）を実行します。</li>
        <li><strong>移行後の設定</strong>や NDMF プレビュー・ビルドを確認してシーンを保存してください。未移行の他シーンや Prefab のため、旧パッケージ・1.3.x 互換ブリッジは入れたままにしても問題ありません（後からの削除は任意です）。</li>
        <li>Meshia Kai をアンインストールしたい場合は、Unity を閉じて VCC・ALCOM から <code>io.github.drcain1.meshia-kai</code> を削除してください。NDMF による非破壊ツールのため、元のアバターメッシュは変更されません。</li>
      </ol>
    </div>
  </div>
</section>

<a class="card compare-card" href="../comparisons/70k/">
  <span class="compare-icon" aria-hidden="true">
    <svg viewBox="0 0 56 44" fill="none" xmlns="http://www.w3.org/2000/svg">
      <rect x="2" y="4" width="52" height="36" rx="5" stroke="#4B3AA1" stroke-width="1.6"/>
      <rect x="3" y="5" width="25" height="34" rx="4" fill="rgba(99,99,247,.25)"/>
      <rect x="28" y="5" width="25" height="34" rx="4" fill="rgba(255,147,84,.25)"/>
      <line x1="28" y1="2" x2="28" y2="42" stroke="#FFC859" stroke-width="2"/>
      <path d="M21 22h-6m3-3-3 3 3 3M35 22h6m-3-3 3 3-3 3" stroke="#f4f3fc" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round"/>
    </svg>
  </span>
  <div>
    <h2>View the 70k avatar comparison / 7万ポリゴンの比較を見る →</h2>
    <p>Compare original and simplified renders, with the measured build count and visual tradeoffs.<br><span lang="ja">元モデルと軽量化後のレンダリング比較、実測ポリゴン数、見た目のトレードオフを確認できます。</span></p>
  </div>
</a>

<footer>
  <a href="{repo_escaped}">GitHub repository</a>
  <a href="{repo_escaped}/releases">Releases</a>
  <a href="{repo_escaped}/blob/main/docs/FORK_DISTRIBUTION.md">Migration &amp; release status</a>
  <a href="../">API documentation</a>
</footer>
</main>
<script>
(()=>{{const b=document.getElementById('copy-url'),u=document.getElementById('vpm-url');if(!b||!u)return;
b.addEventListener('click',()=>{{const t=u.textContent;
(navigator.clipboard?navigator.clipboard.writeText(t):Promise.reject()).then(()=>{{b.textContent='Copied! / コピー済み';setTimeout(()=>b.textContent='Copy / コピー',1800);}},()=>{{const r=document.createRange();r.selectNodeContents(u);const s=window.getSelection();s.removeAllRanges();s.addRange(r);}});}});}})();
</script>
</html>'''
    (out / "index.html").write_text(page, encoding="utf-8")
    print(f"Listing contains {count} versions")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=("pack", "listing", "validate", "release-check"))
    parser.add_argument("--out", type=Path, default=ROOT / "dist")
    parser.add_argument("--empty", action="store_true", help="Build an offline empty listing for review")
    args = parser.parse_args()
    if args.command == "pack":
        pack(args.out)
    elif args.command == "listing":
        build_listing(args.out, args.empty)
    else:
        settings = config()
        validate(json.loads((ROOT / "package.json").read_text(encoding="utf-8")), settings)
        if args.command == "release-check":
            require_distribution_ready(settings)
        print("Validation passed")

# SPDX-License-Identifier: GPL-3.0-only
"""Build the local Jellyfin feed. A public origin requires an external signing key.

The ZIP is reproducible: the same DLL gives the same bytes and checksums. Versions already listed in the manifest of the
output folder (or in --previous) stay listed, so servers on an older build keep a valid entry and a rollback target.
Check the result with verify.py before anything is copied to a server or a feed.

The plugin is GPL-3.0-only. Every ZIP carries LICENSE and NOTICE.md next to the DLL, and next to every ZIP lies
Jellycloud-source_<version>.zip: the files of this folder the DLL was built from, with the scripts and lock files needed to
build it again. Nothing from outside this folder goes into either archive."""
import argparse
import datetime
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
from urllib.parse import urlsplit
import xml.etree.ElementTree as ET
import zipfile

# SHA-256 of the unmodified license text, https://www.gnu.org/licenses/gpl-3.0.txt (35149 bytes).
GPL3 = "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"
SOURCE_SUFFIXES = {".cs", ".csproj", ".json", ".py", ".md", ".html", ".js", ".cjs"}
# The public half of the feed signing key is published with the source; a private key anywhere in the folder stops the build.
SOURCE_NAMES = {"LICENSE", ".gitignore", "jellycloud-plugin-signing.pub.pem"}
BUILD_FOLDERS = {"bin", "obj", "dist", "__pycache__"}


def sources(root):
    """Relative path -> bytes of every source file of the plugin project. Stops at anything that is not plainly source,
    so keys, databases and other local files can neither slip into the archive nor be left out unnoticed."""
    found, strange = {}, []
    home = str(Path.home()).encode()
    for path in sorted(root.rglob("*")):
        relative = path.relative_to(root)
        if BUILD_FOLDERS.intersection(relative.parts) or path.name == ".DS_Store" or path.is_dir(): continue
        if path.is_symlink() or not (path.suffix in SOURCE_SUFFIXES or path.name in SOURCE_NAMES):
            strange.append(str(relative))
            continue
        data = path.read_bytes()
        if b"PRIVATE " + b"KEY-----" in data or home in data: strange.append(str(relative) + " (key or local path inside)")
        found[relative.as_posix()] = data
    if strange: sys.exit("Not part of the source archive, move or remove first: " + ", ".join(strange))
    return found


def package():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--origin", help="HTTPS directory containing the ZIP. May contain {version}, replaced by the version "
                        "being built: GitHub Releases keep every version under its own tag, for example "
                        "https://github.com/KaterBeratung/Jellycloud-Plugin/releases/download/v{version}")
    parser.add_argument("--signing-key", type=Path, help="Local PEM key outside the source tree")
    parser.add_argument("--previous", type=Path, help="Manifest of the published feed whose older versions stay listed")
    parser.add_argument("--changelog", default="Optional detail of the personal statistics (second consent), optional read-only "
                        "connection to Radarr and Sonarr, optional Live Activities. Database schema 6: back up the database "
                        "and the keys folder before updating; an older plugin cannot open schema 6.")
    parser.add_argument("--out", type=Path, help="Output folder (default: dist/<abi>/local or release)")
    parser.add_argument("--license", type=Path, help="Kept for older calls: LICENSE of this folder is always stored in the "
                        "ZIP; a file named here must be that same text.")
    args = parser.parse_args()
    root = Path(__file__).resolve().parent
    if args.origin:
        url = urlsplit(args.origin)
        if (url.scheme != 'https' or not url.hostname or url.username is not None
                or url.query or url.fragment or not args.signing_key):
            parser.error("Public feeds require an HTTPS directory and --signing-key.")
    if args.signing_key and root in args.signing_key.resolve().parents:
        parser.error("Keep the private key outside the plugin project.")
    terms, notice = (root / "LICENSE").read_bytes(), (root / "NOTICE.md").read_bytes()
    if hashlib.sha256(terms).hexdigest() != GPL3: parser.error("LICENSE is not the unmodified text of the GPL, version 3.")
    if args.license and args.license.read_bytes() != terms: parser.error("--license differs from LICENSE of this folder.")
    if args.origin and b"RECHTEINHABER-OFFEN" in notice:
        parser.error("NOTICE.md does not name the rights holder yet. Enter the name and remove the marker line first.")
    files = sources(root)
    commit = None
    try:
        state = subprocess.run(["git", "-C", str(root), "status", "--porcelain", "--", "."], capture_output=True, text=True)
    except FileNotFoundError:
        state = None
    # Inside a repository a public version is built from a commit: the tag then names exactly the published source.
    # The unpacked source archive is no repository; there the files of the folder are the source.
    if state is not None and state.returncode == 0:
        listed = subprocess.run(["git", "-C", str(root), "ls-files", "-z", "--", "."], capture_output=True, text=True, check=True)
        tracked = set(listed.stdout.split("\0")) - {""}
        if tracked and args.origin and (state.stdout.strip() or tracked != set(files)):
            parser.error("The plugin folder differs from its last commit. Commit first, then build the public feed.")
        if tracked and not state.stdout.strip():
            commit = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"], capture_output=True, text=True).stdout.strip()

    project = root / "Jellyfin.Plugin.Jellycloud.csproj"
    manifest = ET.parse(project)
    version = manifest.findtext("./PropertyGroup/Version")
    abi = manifest.find("./ItemGroup/PackageReference[@Include='Jellyfin.Controller']").get("Version") + ".0"
    subprocess.run(["dotnet", "restore", str(project), "--locked-mode"], check=True)
    subprocess.run(["dotnet", "build", str(project), "-c", "Release", "--no-restore"], check=True)
    dll = root / "bin/Release/net10.0" / (project.stem + ".dll")
    out = args.out or root / "dist" / abi / ("release" if args.origin else "local")
    out.mkdir(parents=True, exist_ok=True)
    archive = out / f"Jellycloud_{version}.zip"
    bundle = out / f"Jellycloud-source_{version}.zip"
    before = {f: f.read_bytes() for f in (archive, bundle) if f.exists()}
    # Fixed entry time and mode: the archives depend on the DLL and on the files of this folder alone.
    def entry(name):
        info = zipfile.ZipInfo(name, date_time=(2020, 1, 1, 0, 0, 0))
        info.compress_type = zipfile.ZIP_DEFLATED
        info.external_attr = 0o644 << 16
        return info
    with zipfile.ZipFile(archive, "w") as z:
        z.writestr(entry(dll.name), dll.read_bytes(), compresslevel=9)
        z.writestr(entry("LICENSE"), terms, compresslevel=9)
        z.writestr(entry("NOTICE.md"), notice, compresslevel=9)
    with zipfile.ZipFile(bundle, "w") as z:
        for name in sorted(files): z.writestr(entry(f"Jellycloud.Plugin-{version}/{name}"), files[name], compresslevel=9)
    data = archive.read_bytes()
    changed = [f for f in before if before[f] != f.read_bytes()]
    if args.origin and changed:
        # A published version never changes its bytes: servers that already installed it would no longer match the feed,
        # and the published source would no longer be the source of the published DLL.
        for f in before: f.write_bytes(before[f])
        parser.error(", ".join(f.name for f in changed) + " exist in the release folder with other bytes. Raise the version instead.")
    index = out / "manifest.json"
    older, stamp = [], None
    for source in (args.previous, index):
        if source and source.exists():
            for item in json.loads(source.read_text())[0]["versions"]:
                if item["version"] == version:
                    # Unchanged bytes keep their first timestamp, so a rebuild does not look like a new release.
                    if item["checksum"] == hashlib.md5(data, usedforsecurity=False).hexdigest(): stamp = item["timestamp"]
                elif item["version"] not in {o["version"] for o in older}:
                    older.append(item)
    # Older versions keep the address they were published under; only the version built now takes --origin.
    base = args.origin.rstrip("/").replace("{version}", version) if args.origin else "https://local.invalid"
    feed = [{
        "guid": "7af1c395-b439-4982-825c-c2afab792496", "name": "Jellycloud",
        "description": "Optional Jellycloud Player integration", "overview": "Plugin discovery",
        "owner": "Jellycloud", "category": "General",
        "versions": [{
            "version": version, "targetAbi": abi, "sourceUrl": base + "/" + archive.name,
            "changelog": args.changelog,
            "checksum": hashlib.md5(data, usedforsecurity=False).hexdigest(),
            "timestamp": stamp or datetime.datetime.now(datetime.timezone.utc).isoformat()
        }] + sorted(older, key=lambda o: [int(n) for n in o["version"].split(".")], reverse=True)
    }]
    index.write_text(json.dumps(feed, indent=2) + "\n")
    # Archives of older versions that are still in the folder stay covered by the checksums (rollback target).
    kept = [f for o in feed[0]["versions"][1:] for f in (out / f"Jellycloud_{o['version']}.zip",
                                                         out / f"Jellycloud-source_{o['version']}.zip") if f.exists()]
    sums = out / "SHA256SUMS"
    sums.write_text("".join(f"{hashlib.sha256(f.read_bytes()).hexdigest()}  {f.name}\n"
                            for f in [archive, bundle] + kept + [index]))
    signature = out / "SHA256SUMS.sig"
    signature.unlink(missing_ok=True)
    if args.signing_key:
        # A protected key asks for its password on the terminal. JELLYCLOUD_SIGNING_PASS hands it over without a prompt
        # (read from the environment by openssl itself, so it appears in no argument list and no log).
        secret = ["-passin", "env:JELLYCLOUD_SIGNING_PASS"] if os.environ.get("JELLYCLOUD_SIGNING_PASS") else []
        subprocess.run(["openssl", "dgst", "-sha256", "-sign", str(args.signing_key)] + secret +
                       ["-out", str(signature), str(sums)], check=True)
    print(out)
    print("Source:", bundle.name, "from commit " + commit if commit else "from the files of this folder (no clean commit)")


if __name__ == "__main__":
    package()

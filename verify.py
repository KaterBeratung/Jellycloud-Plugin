# SPDX-License-Identifier: GPL-3.0-only
"""Check a feed folder built by package.py before it is installed or published. Exits non-zero on the first mismatch.

  python3 verify.py dist/12.4.0.0/local
  python3 verify.py dist/12.4.0.0/release --public-key PUBLIC.pem   (signature is then required)
  python3 verify.py dist/12.4.0.0/release --previous published-manifest.json   (an update must not rewrite history)
  python3 verify.py dist/12.4.0.0/local --installed /path/to/plugins/Jellycloud_0.6.0.0   (what the server really loads)
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
from urllib.parse import urlsplit
import zipfile

GUID = "7af1c395-b439-4982-825c-c2afab792496"
DLL = "Jellyfin.Plugin.Jellycloud.dll"
# SHA-256 of the unmodified license text, https://www.gnu.org/licenses/gpl-3.0.txt (35149 bytes).
GPL3 = "3972dc9744f6499f0f9b2dbf76696f2ae7ad8af9b23dde66d6af86c9dfb36986"


def fail(text):
    sys.exit("FEHLER: " + text)


def verify():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    parser.add_argument("--public-key", type=Path, help="PEM public key; makes SHA256SUMS.sig mandatory")
    parser.add_argument("--origin", help="Expected HTTPS directory of the newest version. With {version} in it (GitHub "
                        "Releases: .../releases/download/v{version}) every listed version must lie under its own directory")
    parser.add_argument("--previous", type=Path, help="Manifest of the feed as published before: its versions must still be "
                        "listed with the same checksum, and the newest version must be newer")
    parser.add_argument("--require-license", action="store_true", help="The newest ZIP must carry LICENSE and NOTICE.md")
    parser.add_argument("--require-source", action="store_true", help="The source archive of the newest version must be there")
    parser.add_argument("--installed", type=Path, help="Plugin folder of a server: must hold exactly the DLL of the newest ZIP")
    args = parser.parse_args()
    folder = args.folder
    sums = folder / "SHA256SUMS"
    listed = {}
    for line in sums.read_text().splitlines():
        digest, name = line.split("  ", 1)
        if "/" in name or name.startswith("."): fail("unerwarteter Name in SHA256SUMS: " + name)
        listed[name] = digest
    for name, digest in listed.items():
        if hashlib.sha256((folder / name).read_bytes()).hexdigest() != digest: fail("SHA-256 passt nicht: " + name)
    if "manifest.json" not in listed: fail("manifest.json fehlt in SHA256SUMS")

    signature = folder / "SHA256SUMS.sig"
    if args.public_key:
        if not signature.exists(): fail("SHA256SUMS.sig fehlt")
        done = subprocess.run(["openssl", "dgst", "-sha256", "-verify", str(args.public_key), "-signature",
                               str(signature), str(sums)], capture_output=True, text=True)
        if done.returncode != 0: fail("Signatur ungültig")
    elif signature.exists():
        fail("Signatur vorhanden, aber kein --public-key zum Prüfen angegeben")

    feed = json.loads((folder / "manifest.json").read_text())
    if len(feed) != 1 or feed[0]["guid"] != GUID: fail("Manifest: unerwartetes Plugin")
    versions = feed[0]["versions"]
    numbers = [[int(n) for n in v["version"].split(".")] for v in versions]
    if numbers != sorted(numbers, reverse=True) or len({tuple(n) for n in numbers}) != len(numbers):
        fail("Manifest: Versionen nicht absteigend oder doppelt")
    origins = set()
    for item in versions:
        link = urlsplit(item["sourceUrl"])
        if link.scheme != "https" or link.username is not None or link.query or link.fragment:
            fail("Manifest: sourceUrl von " + item["version"])
        # One directory for all versions, or one per version that ends in the version tag (GitHub Releases: .../v0.6.0.0).
        place = item["sourceUrl"].rsplit("/", 1)[0]
        origins.add(place[:-len("/v" + item["version"])] if place.endswith("/v" + item["version"]) else place)
        if args.origin and "{version}" in args.origin and place != args.origin.rstrip("/").replace("{version}", item["version"]):
            fail("Manifest: sourceUrl von " + item["version"] + " passt nicht zu --origin")
        if item["sourceUrl"].rsplit("/", 1)[1] != f"Jellycloud_{item['version']}.zip": fail("Manifest: Dateiname von " + item["version"])
        if len(item["targetAbi"].split(".")) != 4 or len(item["checksum"]) != 32: fail("Manifest: Eintrag " + item["version"])
        # An older ZIP that is still in the folder is a rollback target and must be the one the manifest names.
        kept = folder / f"Jellycloud_{item['version']}.zip"
        if kept.exists():
            if kept.name not in listed: fail(kept.name + " fehlt in SHA256SUMS")
            if hashlib.md5(kept.read_bytes(), usedforsecurity=False).hexdigest() != item["checksum"]:
                fail("Manifest: Prüfsumme passt nicht zu " + kept.name)
    if len(origins) != 1: fail("Manifest: Versionen liegen unter verschiedenen Adressen")
    if args.previous:
        earlier = json.loads(args.previous.read_text())
        if len(earlier) != 1 or earlier[0]["guid"] != GUID: fail("--previous: unerwartetes Plugin")
        now = {v["version"]: v for v in versions}
        for item in earlier[0]["versions"]:
            if item["version"] not in now: fail("veröffentlichte Version fehlt im neuen Manifest: " + item["version"])
            if now[item["version"]]["checksum"] != item["checksum"]: fail("veröffentlichte Version geändert: " + item["version"])
        top = max([int(n) for n in v["version"].split(".")] for v in earlier[0]["versions"])
        if numbers[0] < top: fail("neueste Version ist älter als die veröffentlichte")
    newest = versions[0]
    archive = folder / f"Jellycloud_{newest['version']}.zip"
    if archive.name not in listed: fail(archive.name + " fehlt in SHA256SUMS")
    data = archive.read_bytes()
    if hashlib.md5(data, usedforsecurity=False).hexdigest() != newest["checksum"]: fail("Manifest: Prüfsumme passt nicht zum ZIP")
    url = urlsplit(newest["sourceUrl"])
    if url.scheme != "https" or not newest["sourceUrl"].endswith("/" + archive.name): fail("Manifest: sourceUrl")
    if args.origin and newest["sourceUrl"] != args.origin.rstrip("/").replace("{version}", newest["version"]) + "/" + archive.name:
        fail("Manifest: sourceUrl passt nicht zu --origin")
    if folder.name == "release" and url.hostname.endswith(".invalid"): fail("Freigabe mit Platzhalteradresse")
    # A folder named release is a public feed: license, notices and source belong to it without being asked for.
    public = folder.name == "release"
    with zipfile.ZipFile(archive) as z:
        # The DLL with the license and the notices. Packages built before the license was fixed hold the DLL alone
        # (or with LICENSE): still accepted for local folders. Nothing else.
        if z.namelist() not in ([DLL], [DLL, "LICENSE"], [DLL, "LICENSE", "NOTICE.md"]):
            fail("ZIP enthält nicht genau die Plugin-DLL (mit LICENSE und NOTICE.md)")
        if z.testzip() is not None: fail("ZIP beschädigt")
        dll = z.read(DLL)
        if "LICENSE" in z.namelist() and hashlib.sha256(z.read("LICENSE")).hexdigest() != GPL3:
            fail("LICENSE im ZIP ist nicht der unveränderte Text der GPL, Version 3")
        if (args.require_license or public) and z.namelist() != [DLL, "LICENSE", "NOTICE.md"]:
            fail("ZIP enthält Lizenztext und Hinweise nicht")
        if public and b"RECHTEINHABER-OFFEN" in z.read("NOTICE.md"): fail("NOTICE.md nennt den Rechteinhaber noch nicht")
    source = folder / f"Jellycloud-source_{newest['version']}.zip"
    if source.exists():
        if source.name not in listed: fail(source.name + " fehlt in SHA256SUMS")
        prefix = f"Jellycloud.Plugin-{newest['version']}/"
        with zipfile.ZipFile(source) as z:
            if z.testzip() is not None: fail("Quelltextarchiv beschädigt")
            names = z.namelist()
            for name in names:
                parts = name.split("/")
                if not name.startswith(prefix) or ".." in parts or {"bin", "obj", "dist"}.intersection(parts):
                    fail("Quelltextarchiv: unerwarteter Eintrag " + name)
            for needed in ("LICENSE", "NOTICE.md", "Jellyfin.Plugin.Jellycloud.csproj", "packages.lock.json", "package.py", "verify.py"):
                if prefix + needed not in names: fail("Quelltextarchiv: es fehlt " + needed)
            if hashlib.sha256(z.read(prefix + "LICENSE")).hexdigest() != GPL3: fail("Quelltextarchiv: LICENSE ist nicht der Text der GPL, Version 3")
            if f"<Version>{newest['version']}</Version>".encode() not in z.read(prefix + "Jellyfin.Plugin.Jellycloud.csproj"):
                fail("Quelltextarchiv gehört nicht zur Version des Manifests")
    elif args.require_source or public:
        fail("Quelltextarchiv fehlt: " + source.name)
    # The assembly version is stored as UTF-16 in the version resource.
    if newest["version"].encode("utf-16-le") not in dll: fail("DLL trägt nicht die Version des Manifests")
    if args.installed:
        found = sorted(f.name for f in args.installed.glob("*.dll"))
        if found != [DLL]: fail("Plugin-Ordner enthält nicht genau eine Jellycloud-DLL: " + ", ".join(found))
        if (args.installed / DLL).read_bytes() != dll: fail("installierte DLL ist nicht die des geprüften ZIP")
    print(f"Geprüft: {archive.name}, Ziel-ABI {newest['targetAbi']}, {len(versions)} Version(en) im Manifest, "
          f"Signatur {'gültig' if args.public_key else 'nicht vorhanden (lokales Paket)'}")
    print("SHA-256 " + listed[archive.name])
    if source.exists(): print("Quelltext " + source.name + ", SHA-256 " + listed[source.name])


if __name__ == "__main__":
    verify()

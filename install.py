# SPDX-License-Identifier: GPL-3.0-only
"""Install, update or roll back the plugin in a local Jellyfin plugin folder. Prepared on 13.12.2026, never run.

Nothing here talks to a server or a network: it copies files between folders you name. Stop Jellyfin first; the script
refuses to run without --server-stopped because a running server holds the database and the old DLL open.

  python3 install.py dist/12.4.0.0/local --plugin-folder PLUGINS/Jellycloud --data-folder DATA --backups BACKUPS --server-stopped
  python3 install.py --rollback BACKUPS/Jellycloud-20261213-101500 --plugin-folder ... --data-folder ... --server-stopped

--plugin-folder  where Jellyfin loads the DLL from (one folder for this plugin only)
--data-folder    the plugin's data folder with installation.db and keys (shown by Jellyfin as the plugin's data path)
--backups        a folder outside both, readable by the server account only: it holds the keys

An update first verifies the feed folder (verify.py, with --public-key when given), then copies DLL, installation.db and
keys into a new backup folder, checks that copy, and only then replaces the DLL. Database and keys are never changed by this
script: the plugin migrates the schema itself at the next start. A rollback puts DLL, database and keys back as they were;
bindings and settings created after the backup are lost, which the script says before it does anything.
"""
import argparse
import datetime
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

DLL = "Jellyfin.Plugin.Jellycloud.dll"


def fail(text):
    sys.exit("FEHLER: " + text)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def tree(folder):
    """Relative path -> SHA-256 of every file below folder."""
    return {str(f.relative_to(folder)): digest(f) for f in sorted(folder.rglob("*")) if f.is_file()}


def private(folder):
    folder.mkdir(parents=True, exist_ok=True)
    if os.name != "nt": folder.chmod(0o700)


def backup(plugin, data, backups):
    target = backups / ("Jellycloud-" + datetime.datetime.now().strftime("%Y%m%d-%H%M%S"))
    if target.exists(): fail("Sicherungsordner existiert schon: " + str(target))
    private(backups)
    private(target)
    if (plugin / DLL).exists(): shutil.copy2(plugin / DLL, target / DLL)
    database = data / "installation.db"
    if database.exists():
        for extra in ("-wal", "-journal"):
            if (data / ("installation.db" + extra)).exists(): fail("Datenbank noch in Gebrauch (" + extra + "): Server wirklich gestoppt?")
        shutil.copy2(database, target / "installation.db")
        if digest(database) != digest(target / "installation.db"): fail("Sicherung der Datenbank stimmt nicht")
    keys = data / "keys"
    if keys.exists():
        shutil.copytree(keys, target / "keys")
        private(target / "keys")
        if tree(keys) != tree(target / "keys"): fail("Sicherung der Schlüssel stimmt nicht")
    # Database and keys only work together: never keep one without the other.
    if database.exists() != keys.exists(): fail("Datenordner unvollständig: installation.db und keys gehören zusammen")
    return target


def install():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("feed", type=Path, nargs="?", help="Folder built by package.py")
    parser.add_argument("--rollback", type=Path, help="Backup folder written by an earlier run")
    parser.add_argument("--plugin-folder", type=Path, required=True)
    parser.add_argument("--data-folder", type=Path, required=True)
    parser.add_argument("--backups", type=Path)
    parser.add_argument("--public-key", type=Path, help="PEM public key of the feed signature")
    parser.add_argument("--server-stopped", action="store_true", help="Confirms that Jellyfin is not running")
    parser.add_argument("--yes", action="store_true", help="Do not ask before a rollback")
    args = parser.parse_args()
    plugin, data = args.plugin_folder.resolve(), args.data_folder.resolve()
    if not args.server_stopped: fail("Jellyfin zuerst stoppen und --server-stopped angeben")
    if bool(args.feed) == bool(args.rollback): fail("entweder einen Feed-Ordner oder --rollback angeben")
    others = sorted(f.name for f in plugin.glob("*.dll") if f.name != DLL) if plugin.exists() else []
    if others: fail("Plugin-Ordner enthält fremde DLLs: " + ", ".join(others))

    if args.rollback:
        source = args.rollback.resolve()
        if not (source / DLL).exists(): fail("Sicherung enthält keine DLL")
        if (source / "installation.db").exists() != (source / "keys").exists(): fail("Sicherung unvollständig")
        print("Zurück auf den Stand von", source.name, "- Kopplungen und Einstellungen, die danach entstanden sind, gehen verloren.")
        if not args.yes and input("Fortfahren? (ja) ").strip().lower() != "ja": fail("abgebrochen")
        # The current state is kept too, so a mistaken rollback can be undone.
        kept = backup(plugin, data, source.parent)
        plugin.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source / DLL, plugin / DLL)
        if (source / "installation.db").exists():
            data.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source / "installation.db", data / "installation.db")
            if (data / "keys").exists(): shutil.rmtree(data / "keys")
            shutil.copytree(source / "keys", data / "keys")
            private(data / "keys")
            if tree(source / "keys") != tree(data / "keys") or digest(source / "installation.db") != digest(data / "installation.db"):
                fail("Wiederherstellung stimmt nicht mit der Sicherung überein; vorheriger Stand liegt in " + str(kept))
        print("Wiederhergestellt. Vorheriger Stand gesichert in", kept)
        return

    if not args.backups: fail("--backups angeben")
    backups = args.backups.resolve()
    for inside in (plugin, data):
        if backups == inside or inside in backups.parents: fail("--backups muss außerhalb von Plugin- und Datenordner liegen")
    check = [sys.executable, str(Path(__file__).resolve().parent / "verify.py"), str(args.feed)]
    if args.public_key: check += ["--public-key", str(args.public_key)]
    if subprocess.run(check).returncode != 0: fail("Feed-Ordner nicht geprüft, nichts geändert")
    archive = max(args.feed.glob("Jellycloud_*.zip"), key=lambda f: [int(n) for n in f.stem.split("_")[1].split(".")])
    with zipfile.ZipFile(archive) as z: dll = z.read(DLL)
    target = backup(plugin, data, backups)
    plugin.mkdir(parents=True, exist_ok=True)
    # Written next to the old DLL and moved into place: there is never a half-written DLL under the final name.
    pending = plugin / (DLL + ".neu")
    pending.write_bytes(dll)
    if pending.read_bytes() != dll: fail("DLL nicht vollständig geschrieben, alte DLL unverändert")
    os.replace(pending, plugin / DLL)
    print("Installiert:", archive.name)
    print("Sicherung des vorherigen Stands:", target)
    print("Jetzt Jellyfin starten und im Dashboard Version und Zustand der Zustellung ansehen.")
    print("Zurück:", f"python3 install.py --rollback {target} --plugin-folder {plugin} --data-folder {data} --server-stopped")


if __name__ == "__main__":
    install()

# Jellycloud-Plugin: signierte Veröffentlichung (Vorbereitung, Stand 13.12.2026)

**Es gibt noch kein Release.** Kein Paket gebaut, kein Skript gelaufen, nichts veröffentlicht; die Adresse des Manifests antwortet
bis zum ersten Release mit 404. Eingerichtet sind seit dem 13.12.2026: die Lizenz (GPL-3.0-only, Abschnitt 1a), GitHub als
Installations- und Updatequelle (Abschnitt 1b) und der Signaturschlüssel (Abschnitt 2). Diese Anleitung beschreibt den Ablauf,
sobald der Rechteinhaber eingetragen ist und die Tests freigegeben wurden. Die Werkzeuge dazu liegen im Ordner: `package.py` (Feed bauen und signieren), `verify.py` (Feed prüfen), `install.py`
(installieren, aktualisieren, zurückgehen).

## 1. Was vor der ersten Veröffentlichung entschieden sein muss

| Entscheidung | Wofür | Stand |
| --- | --- | --- |
| **Lizenz** des Plugins | GPL-3.0-only wie das Paket `Jellyfin.Controller` 12.4.0, gegen das gebaut wird | vorbereitet am 13.12.2026 (Auftrag über den steuernden Thread): `LICENSE`, `NOTICE.md`, Kennzeichnung der Dateien, Text im ZIP, Quelltextarchiv je Version. **Nichts veröffentlicht** |
| **Rechteinhaber** für die Copyright-Zeile | `NOTICE.md` nennt noch keinen Namen; im Projekt steht keiner, erfunden wird keiner. Eintragen, Markierungszeile entfernen | offen; `package.py --origin` und `verify.py` an einem Ordner `release` lehnen bis dahin ab |
| **Fundstelle des Quelltexts** | öffentliches Repository <https://github.com/KaterBeratung/Jellycloud-Plugin> (nur dieser Ordner, ohne die Geschichte des Player-Projekts); je Version zusätzlich das Quelltextarchiv beim Release | eingerichtet (13.12.2026) |
| **Adresse des Feeds** | Manifest: `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/latest/download/manifest.json` (bleibt für alle Versionen gleich und wird von Administratoren in Jellyfin eingetragen). Dateien je Version: `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/download/v<Version>/`. Abschnitt 1b | festgelegt (13.12.2026); **noch kein Release, die Adresse antwortet bis dahin mit 404**. Das lokale Manifest trägt weiter `https://local.invalid` |
| **Signaturschlüssel** und seine öffentliche Fundstelle | zusätzliche Signatur über `SHA256SUMS`, siehe Abschnitt 2 | Schlüssel erzeugt am 13.12.2026 (ECDSA P-256), privater Teil außerhalb aller Repositories; öffentlicher Teil in `jellycloud-plugin-signing.pub.pem`. **Offen:** zweite, unabhängige Fundstelle (Webseite) und eine zweite Kopie des privaten Schlüssels |
| **Datenschutztext** | was das Plugin auf dem Server speichert; Entwurf in `Website/privacy/index.html`, Abschnitt 4.3, deutsch und englisch | Entwurf, nicht veröffentlicht |

Den Feed betreibt GitHub (Releases des öffentlichen Repositorys); ein eigener Server ist nicht nötig.

## 1b. GitHub als Installations- und Updatequelle (eingerichtet am 13.12.2026, noch kein Release)

- **Repository:** <https://github.com/KaterBeratung/Jellycloud-Plugin>, öffentlich, Zweig `main`. Es enthält genau die Dateien dieses Ordners. Entwickelt wird im
  privaten Projekt des Players; freigabefähige Stände werden als gewöhnliche Commits nach `main` übernommen (nie mit
  `--force`, nie mit Dateien von außerhalb dieses Ordners).
- **Stabile Adresse des Manifests:** `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/latest/download/manifest.json`. GitHub leitet sie auf die Datei `manifest.json` des
  neuesten Release um, das nicht als Vorabversion markiert ist. Sie ändert sich nie; Administratoren tragen nur sie ein.
- **Je Version ein Release** mit dem Tag `v<Version>` (zum Beispiel `v0.6.0.0`) auf dem Commit, aus dem gebaut wurde, und genau
  diesen Dateien: `Jellycloud_<Version>.zip`, `Jellycloud-source_<Version>.zip`, `manifest.json`, `SHA256SUMS`,
  `SHA256SUMS.sig`. Jedes `sourceUrl` im Manifest zeigt auf
  `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/download/v<Version>/Jellycloud_<Version>.zip`.
- **Alte Versionen:** das Manifest jedes Release listet alle früheren Versionen mit ihrer unveränderten Adresse und Prüfsumme
  (`--previous`). Ein veröffentlichtes Release und sein Tag werden deshalb **nie gelöscht, nie neu erzeugt und nie mit anderen
  Dateien belegt**; ein Fehler wird mit einer höheren Versionsnummer behoben. Jellyfin bietet im Katalog jede gelistete Version
  zur Installation an (Zurückgehen: Abschnitt 5).
- **Zurückziehen eines Release:** bei GitHub als Vorabversion markieren oder das vorige Release als „latest“ setzen; die stabile
  Adresse liefert dann wieder das vorige Manifest. Die Dateien bleiben liegen.
- **Kein Automatismus:** das Repository hat keine Workflows; ein Release entsteht nur von Hand nach Abschnitt 3 und nur auf
  ausdrückliches Wort.
- **Bis zum ersten Release** gibt es kein Manifest (bewusst kein leeres): Jellyfin meldet für die Adresse dann einen Fehler
  beim Laden des Repositorys. Die Adresse erst weitergeben, wenn das erste Release steht.
- **Nicht geprüft** (Teststopp): dass Jellyfin 12.4 der Umleitung von `releases/latest/download` folgt. Für die ZIPs unter
  `releases/download` ist das der übliche Weg anderer Plugins; für das Manifest beim ersten Release im Labor ansehen. Fällt es
  durch, bleibt als Ausweg ein Zweig `feed` mit `manifest.json` unter `raw.githubusercontent.com` (dann **vor** der ersten
  Weitergabe der Adresse entscheiden).

## 1a. Lizenz: was geprüft und vorbereitet ist (13.12.2026, nur gelesen und geschrieben)

- **Grundlage:** `Jellyfin.Controller` 12.4.0 und seine Jellyfin-Pakete nennen in ihrer Paketbeschreibung `GPL-3.0-only`
  (lokaler NuGet-Bestand, Quellstand `83d0d0e7`). Das Plugin leitet von Klassen dieser Pakete ab.
- **Herkunft des Plugins:** alle Dateien des Ordners stammen aus diesem Repository (14 Commits eines Kontos, seit dem
  12.12.2026); kein Hinweis auf übernommenen fremden Quelltext in den Dateien. Die Notizen nennen das Jellyfin-Plugin-Template
  (GPL-3.0) und JellyTV (AGPL-3.0) als gelesene Referenzen mit der Vorgabe „eigene Implementierung“. **Nicht geprüft:** ein
  Vergleich Zeile für Zeile mit diesen Quellen.
- **Drittkomponenten:** die DLL enthält nur eigenen Code; gebaut wird gegen Jellyfin (GPL-3.0-only),
  `Microsoft.Data.Sqlite.Core` (MIT), `SQLitePCLRaw.core` (Apache-2.0) und ASP.NET Core (MIT), alle mit der GPL 3 vereinbar
  und nicht im Paket. Vollständige Liste mit den Angaben aus den Paketen: [NOTICE.md](NOTICE.md).
- **Lizenztext:** `LICENSE` ist bytegleich mit <https://www.gnu.org/licenses/gpl-3.0.txt> (abgerufen am 13.12.2026, 35149
  Bytes, SHA-256 `3972dc97…b36986`); `package.py` und `verify.py` prüfen diese Prüfsumme.
- **Bekannte Unschärfe bei Jellyfin selbst:** das Server-Repository trägt den Text der GPL 2, die Pakete erklären
  `GPL-3.0-only` ([Entwicklungsplan, Abschnitt 3](../../Notizen/entwicklungsplan-jellycloud-plugin-relay.md)). Das Plugin
  folgt der Erklärung der Pakete, wie das Plugin-Template von Jellyfin. Eine rechtliche Bewertung ist das nicht.
- **Hinweis im Dashboard:** die Seite des Plugins nennt seit dem 13.12.2026 am Ende Lizenz, Gewährleistungsausschluss und
  die Fundstelle des Quelltexts (`Host/dashboard.html`; geschrieben, nie im Server gesehen). Die Adresse des Push-Dienstes
  steht im Quelltext und ist mit ihm öffentlich.
- **Vor der Veröffentlichung lesen:** `README.md` und diese Datei gehen ins Quelltextarchiv; sie enthalten Arbeitsstände
  („nie gelaufen“, Pilot), bei einer Mustersuche am 13.12. (Pfade, Adressen, Schlüssel, Namen) fand sich nichts Privates; ganz gelesen hat sie dafür
  niemand. Der Verweis auf die Notizen des Monorepos in Abschnitt 1a führt im Archiv ins Leere.

## 2. Schlüsselverwaltung

Jellyfin selbst prüft beim Installieren aus einem Repository nur die MD5-Prüfsumme aus dem Manifest gegen das geladene ZIP. Das
schützt vor Übertragungsfehlern, nicht vor einem veränderten Feed. Deshalb gibt es zusätzlich eine eigene Signatur über
`SHA256SUMS`, die `verify.py` und `install.py` mit `--public-key` verlangen.

- **Stand (13.12.2026):** der Schlüssel ist erzeugt, ECDSA P-256 (benannte Kurve `prime256v1`), privater Teil als
  verschlüsseltes PKCS#8 (AES-256) auf dem Rechner des Betreibers, außerhalb aller Repositories und nur für sein Benutzerkonto
  lesbar; das Passwort ist zufällig und liegt nur im Schlüsselbund des Systems (jeder Zugriff fragt nach). Signiert wurde damit noch nichts, auch nicht zur Probe. Öffentlicher Teil:
  [jellycloud-plugin-signing.pub.pem](jellycloud-plugin-signing.pub.pem), SHA-256 über den DER-kodierten öffentlichen Schlüssel
  (`openssl pkey -pubin -in jellycloud-plugin-signing.pub.pem -outform DER | shasum -a 256`):
  `40d0a1a21653e5edd29ab4996e340ec6e1fd5ad290f57040fe9dc18e6bdac688`
- **Noch zu tun (Betreiber):** eine zweite, verschlüsselte Kopie des privaten Schlüssels an einem anderen Ort samt Passwort
  (zum Beispiel Passwortmanager); der Fingerabdruck an einer zweiten, von GitHub unabhängigen Stelle (Webseite). Bis dahin
  gibt es nur die Fundstelle im Repository.
- **Erzeugen** (so ist es geschehen; einmal, auf einem Rechner des Inhabers, außerhalb jedes Projektordners; `package.py` lehnt einen Schlüssel im
  Quelltextbaum ab): ein Schlüsselpaar, das `openssl dgst -sha256 -sign` verarbeitet, zum Beispiel ECDSA P-256:
  `openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out <Ordner außerhalb>/jellycloud-plugin-signing.pem` und
  `openssl pkey -in … -pubout -out jellycloud-plugin-signing.pub.pem`. Den privaten Schlüssel mit Passwort schützen
  (`-aes256`) und nur für das Benutzerkonto lesbar ablegen.
- **Aufbewahren:** privater Schlüssel nie im Repository, nie in einer Sicherung des Projekts (`Tools/backup.sh` schließt
  Sensibles aus; der Schlüssel liegt ohnehin außerhalb), nie auf dem Feed-Server, nie in einem CI-Dienst, solange nicht
  ausdrücklich entschieden. Eine verschlüsselte Kopie an einem zweiten Ort (Verlust des Schlüssels heißt: neuer Schlüssel,
  alle Administratoren müssen ihn neu beziehen).
- **Öffentliche Fundstelle:** der öffentliche Schlüssel und sein SHA-256-Fingerabdruck an **zwei unabhängigen Orten**, zum
  Beispiel im Feed-Verzeichnis und auf der Webseite oder im README des öffentlichen Repositorys. Wer nur den Feed ändert, kann
  dann nicht unbemerkt auch den Schlüssel tauschen.
- **Wechsel:** neuen Schlüssel erzeugen, den nächsten Feed mit dem alten **und** eine Ankündigung mit dem neuen Fingerabdruck
  veröffentlichen, eine Version später mit dem neuen signieren. Bei Verdacht auf Missbrauch sofort wechseln und an beiden
  Fundstellen den alten als ungültig nennen.
- Der Signaturschlüssel hat nichts mit dem Installationsschlüssel eines Servers, den Schlüsseln des Push-Dienstes oder den
  Apple-Zertifikaten zu tun und wird mit keinem davon geteilt.

## 3. Ablauf einer Veröffentlichung

### 3.1 Vorher (nach der Testfreigabe)

1. `dotnet run --project checks` und, im isolierten Jellyfin 12.4, `node checks/host.cjs`: beides muss bestehen. Für 0.6.0.0
   sind die Fälle zu Statistik-Einzelheiten, Warteschlange, Live-Aktivitäten, ersten Folgen und geschlossenen Anfragen
   vorbereitet und **nie gelaufen**.
2. Versionsnummer in `Jellyfin.Plugin.Jellycloud.csproj` prüfen (heute 0.6.0.0) und den Text für `--changelog` festlegen.
3. Das Manifest des bisher veröffentlichten Feeds herunterladen (`--previous`), damit ältere Versionen gelistet bleiben und
   keine veröffentlichte Version verändert wird: `curl -fL -o published-manifest.json https://github.com/KaterBeratung/Jellycloud-Plugin/releases/latest/download/manifest.json`
   (entfällt nur beim allerersten Release).
4. Gebaut wird aus einem frischen Klon des öffentlichen Repositorys auf dem Commit, der das Tag bekommt, nicht aus dem
   privaten Projekt: dann nennt `package.py` genau den Commit, den jeder nachlesen kann.

### 3.2 Bauen und signieren

```
JELLYCLOUD_SIGNING_PASS="$(<Befehl, der das Passwort aus dem Schlüsselbund liest>)" \
python3 package.py --origin 'https://github.com/KaterBeratung/Jellycloud-Plugin/releases/download/v{version}' \
    --signing-key <PFAD AUSSERHALB>/jellycloud-plugin-signing.pem --out dist/<Version>/release \
    --previous published-manifest.json --changelog "<Text>"
```

`{version}` bleibt wörtlich so stehen (in einfachen Anführungszeichen): `package.py` setzt die Version aus der Projektdatei
ein; ältere Versionen behalten die Adresse ihres eigenen Release. `--out` mit einem eigenen Ordner je Version, damit genau die
Dateien dieses Release darin liegen (der Ordner muss `release` heißen, daran erkennt `verify.py` einen öffentlichen Feed).
Ohne `JELLYCLOUD_SIGNING_PASS` fragt OpenSSL am Terminal nach dem Passwort des Schlüssels.

Ergebnis im Ausgabeordner: `Jellycloud_<Version>.zip` (DLL, `LICENSE`, `NOTICE.md`; reproduzierbar: dieselbe DLL
ergibt dieselben Bytes), `Jellycloud-source_<Version>.zip` (der Quelltext genau dieser Version),
`manifest.json` (Liste mit einem Plugin, je Version `version`, `targetAbi`, `sourceUrl`, `checksum` als MD5, `timestamp`,
`changelog`), `SHA256SUMS` und `SHA256SUMS.sig`. `dist/` ist nicht in Git.

Lizenz und Quelltext kommen ohne weitere Option mit (vorbereitet am 13.12.2026, **nie gelaufen**): `LICENSE` und `NOTICE.md`
liegen neben der DLL im ZIP, das Quelltextarchiv enthält genau die Dateien dieses Ordners ohne `bin`, `obj`, `dist` unter
`Jellycloud.Plugin-<Version>/`, beide mit fester Zeit und festen Rechten. `package.py` bricht ab, wenn `LICENSE` nicht der
unveränderte Text ist, wenn `NOTICE.md` den Rechteinhaber noch nicht nennt, wenn im Ordner etwas liegt, das kein Quelltext ist
(Schlüssel, Datenbanken, sonstige lokale Dateien), wenn eine Datei einen privaten Schlüssel oder den eigenen Benutzerordner
enthält, oder wenn der Ordner nicht seinem letzten Commit entspricht. Es nennt am Ende den Commit, aus dem gebaut wurde.
Eine veröffentlichte Version ändert weder ZIP noch Quelltextarchiv: schon eine geänderte Dokumentationsdatei verlangt eine
neue Versionsnummer.

### 3.3 Prüfen

```
python3 verify.py dist/<Version>/release --public-key jellycloud-plugin-signing.pub.pem \
    --origin 'https://github.com/KaterBeratung/Jellycloud-Plugin/releases/download/v{version}' --previous published-manifest.json
```

Geprüft werden Signatur, Prüfsummen, Manifest (genau dieses Plugin, HTTPS, Dateinamen, Ziel-ABI), dass keine veröffentlichte
Version verändert ist, dass die neue Version neuer ist, der Inhalt des ZIP samt Version der DLL, der Lizenztext an seiner Prüfsumme und das Quelltextarchiv
(nur Dateien unter `Jellycloud.Plugin-<Version>/`, keine Bauordner, Lizenz, Hinweise, Projektdatei mit derselben Version,
Sperrdatei, Skripte). In einem Ordner `release` sind Lizenz, Hinweise und Quelltextarchiv Pflicht, und eine
Platzhalteradresse oder ein nicht genannter Rechteinhaber fällt durch. Ob das Quelltextarchiv wirklich die DLL ergibt, kann
`verify.py` nicht prüfen: das sichert der Bau aus einem unveränderten Commit.

### 3.4 Hochladen (nur auf ausdrückliches Wort)

Damit kein Administrator ein Manifest ohne ZIP sieht, entsteht das Release als Entwurf mit allen fünf Dateien und wird erst
danach veröffentlicht (ein Entwurf ist unter der stabilen Adresse nicht sichtbar):

```
git tag -a v<Version> <Commit, den package.py genannt hat> -m "Jellycloud-Plugin <Version>" && git push origin v<Version>
gh release create v<Version> --repo KaterBeratung/Jellycloud-Plugin --verify-tag --draft --title "<Version>" --notes "<Text>" \
    dist/<Version>/release/Jellycloud_<Version>.zip dist/<Version>/release/Jellycloud-source_<Version>.zip \
    dist/<Version>/release/SHA256SUMS dist/<Version>/release/SHA256SUMS.sig dist/<Version>/release/manifest.json
gh release edit v<Version> --repo KaterBeratung/Jellycloud-Plugin --draft=false --latest
```

Danach die fünf Dateien von außen in einen leeren Ordner `release` laden (`gh release download v<Version> --dir …/release`) und
`verify.py` wie in 3.3 dagegen laufen lassen, zuletzt die stabile Adresse des Manifests abrufen und mit der Datei des Release
vergleichen. Ein veröffentlichtes Release wird nicht mehr angefasst (Abschnitt 1b).

## 4. Installationsweg für Administratoren

Voraussetzungen: Jellyfin 12.4, HTTPS vor dem Server (die meisten Funktionen des Plugins verweigern ohne HTTPS), ein
Administratorkonto.

**Über das Repository (empfohlen):**
1. Jellyfin › Übersicht › Plugins › Repositories › hinzufügen: Name „Jellycloud“, Adresse
   `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/latest/download/manifest.json` (gibt es erst ab dem ersten Release).
2. Katalog › „Jellycloud“ › installieren, Server neu starten.
3. Plugins › Jellycloud öffnen. **Alles ist aus**, bis es dort eingeschaltet wird (Kopplung, Push, Seerr, Einstellungen,
   Statistik, Radarr und Sonarr, Live-Aktivitäten). Für Seerr: Vorlage und Typen des Webhooks stehen im
   [README](README.md), Abschnitt „Seerr-Webhook: Vorlage und Typen“.
4. Wer die zusätzliche Signatur prüfen will: `SHA256SUMS` und `SHA256SUMS.sig` vom Release laden, den öffentlichen Schlüssel
   aus dem Repository (`jellycloud-plugin-signing.pub.pem`), seinen Fingerabdruck mit Abschnitt 2 und, sobald es sie gibt, mit
   der zweiten Fundstelle vergleichen, `openssl dgst -sha256 -verify <Schlüssel> -signature SHA256SUMS.sig
   SHA256SUMS` und `shasum -a 256 -c SHA256SUMS`.

**Eine bestimmte ältere Version:** im Katalog von Jellyfin die Version wählen, oder ihre Dateien vom Release `v<Version>`
laden (`…/releases/tag/v<Version>`).

**Von Hand mit Prüfung und Sicherung:** die Dateien eines Release in einen Ordner laden, Server stoppen,
`python3 install.py <Feed-Ordner> --plugin-folder … --data-folder … --backups … --public-key <Schlüssel> --server-stopped`.
Das Skript prüft den Feed, sichert DLL, `installation.db` und `keys` (nur für das Serverkonto lesbar), vergleicht die Kopie und
ersetzt erst dann die DLL. Es spricht mit keinem Server und rät keine Pfade.

## 5. Updateweg

- **Repository:** Jellyfin zeigt die neue Version im Katalog; installieren, neu starten. Die Datenbank migriert das Plugin beim
  Start selbst (Schema 1 bis 6, jede Stufe in einer Transaktion); `installation.db` und `keys` bleiben, Kopplungen bleiben gültig.
- **Vor jedem Update sichern:** `installation.db` und den Ordner `keys` aus dem Datenordner des Plugins (`install.py` tut das
  selbst). Ohne `keys` sind Freigaben, der Installationsschlüssel und die API-Schlüssel von Radarr und Sonarr nicht lesbar.
- **App und Plugin sind unabhängig aktualisierbar:** die App fragt die Merkmale des Plugins ab und nutzt nur, was es nennt
  (`Features` in `GET /Jellycloud/v1/capabilities`); ein älteres Plugin bekommt von einer neueren App nichts Neues geschickt,
  eine ältere App ignoriert neue Merkmale.
- **Zurückgehen:** Server stoppen, `python3 install.py --rollback <Sicherung> --plugin-folder … --data-folder …
  --server-stopped` (legt DLL, Datenbank und Schlüssel zurück und sichert vorher den jetzigen Stand). Ein Zurückgehen nur der
  DLL ohne die Datenbank von vor dem Update ist nicht vorgesehen: eine ältere DLL kennt ein neueres Schema nicht. Kopplungen,
  die nach dem Update entstanden sind, gehen beim Zurückgehen verloren.
- **Ältere Versionen bleiben im Feed** (`--previous`), jede unter ihrem eigenen Release, mit unveränderter Prüfsumme; `verify.py` lehnt einen Feed ab, der eine
  veröffentlichte Version ändert.

## 6. Entfernen

Im Dashboard deinstallieren, Server neu starten. Der Datenordner des Plugins (`installation.db`, `keys`) kann dabei liegen
bleiben (im Labor prüfen); wer alles löschen will, entfernt ihn von Hand. Danach in der App unter Einstellungen › Konto erneut prüfen:
Kopplungen, Abgleich über das Plugin, Statistik und Fortschritt entfallen; Mitteilungen laufen über den persönlichen Kanal von
Seerr oder den Abgleich der App weiter.

## 7. Checkliste vor dem ersten öffentlichen Feed

- [x] Lizenz GPL-3.0-only vorbereitet: `LICENSE`, `NOTICE.md`, Kennzeichnung der Dateien, Text und Hinweise im ZIP (13.12.2026, nie gelaufen)
- [ ] Rechteinhaber in `NOTICE.md` eingetragen, Markierungszeile entfernt
- [ ] `README.md`, diese Datei und `NOTICE.md` vor der Veröffentlichung gelesen (gehen ins Quelltextarchiv)
- [ ] Quelltextarchiv der Version liegt beim Release neben dem ZIP und steht in `SHA256SUMS`; ältere Releases bleiben unverändert
- [x] Hinweis auf Lizenz und Quelltext im Dashboard (13.12.2026, Abschnitt „Lizenz und Quelltext“ am Ende der Seite; nie im Server gesehen)
- [x] Feed-Adresse festgelegt (GitHub Releases, Abschnitt 1b)
- [ ] Feed-Adresse erreichbar: erst mit dem ersten Release; dabei prüfen, dass Jellyfin der Umleitung folgt
- [x] Signaturschlüssel erzeugt, privater Teil außerhalb aller Repositories und Sicherungen des Projekts (13.12.2026)
- [ ] zweite, verschlüsselte Kopie des privaten Schlüssels und seines Passworts an einem anderen Ort
- [x] öffentlicher Schlüssel und Fingerabdruck im Repository
- [ ] Fingerabdruck an einer zweiten, von GitHub unabhängigen Stelle (Webseite)
- [ ] Datenschutztext veröffentlicht (deutsch und englisch) und im Dashboard verlinkt
- [ ] `dotnet run --project checks` und `node checks/host.cjs` bestanden, Belege abgelegt
- [ ] `verify.py` mit `--public-key`, `--origin`, `--previous` bestanden, lokal und gegen den geladenen Feed
- [ ] Installation, Update von der vorherigen Version und Zurückgehen im isolierten Jellyfin durchgespielt
- [ ] Push-Dienst in der Fassung, die zu den Merkmalen des Plugins passt (`Services/jellycloud-relay/README.md`, Rollout)
- [ ] Freigabe des Nutzers für die Veröffentlichung

# Jellycloud für Jellyfin 12.4

## Lizenz und Quelltext

Das Plugin steht unter der **GNU General Public License, Version 3 (nur diese Version, `GPL-3.0-only`)**. Der vollständige, unveränderte Text liegt in [LICENSE](LICENSE), Hinweise zu Geltungsbereich, Quelltext und Drittkomponenten in [NOTICE.md](NOTICE.md). Die Lizenz gilt für diesen Ordner; die Jellycloud-Apps und der Push-Dienst sind eigene Programme und gehören nicht dazu.

- **Im Paket:** jedes ZIP enthält neben der DLL `LICENSE` und `NOTICE.md`. Fremder Code ist nicht enthalten: Jellyfin stellt seine Bibliotheken und SQLite zur Laufzeit (`ExcludeAssets="runtime"`).
- **Quelltext je Version:** `package.py` legt neben jedes ZIP `Jellycloud-source_<Version>.zip` mit genau den Dateien dieses Ordners, aus denen die DLL gebaut wurde (Quelltext, Projektdateien, `packages.lock.json`, Prüfungen, `package.py`, `verify.py`, `install.py`, diese Dokumentation), ohne `bin`, `obj`, `dist`. Beide stehen in derselben `SHA256SUMS`. Liegt im Ordner etwas, das kein Quelltext ist, oder steht in einer Datei ein privater Schlüssel oder der eigene Benutzerordner, bricht das Skript ab, statt die Datei mitzunehmen oder still auszulassen. Für einen öffentlichen Feed (`--origin`) muss der Ordner außerdem seinem letzten Commit entsprechen.
- **Bauen aus dem Quelltextarchiv:** .NET SDK 10 und Python ab 3.9, dann im entpackten Ordner `python3 package.py` (lädt die Pakete nach `packages.lock.json` von nuget.org, baut die DLL und legt Paket und Quelltextarchiv unter `dist/12.4.0.0/local` ab), danach `python3 verify.py dist/12.4.0.0/local`. Die eigenen Prüfungen: `dotnet run --project checks`. `checks/host.cjs` braucht ein eigenes Jellyfin-Labor mit einer Datei `lab.cjs`, die nicht Teil dieses Ordners ist.
- **Nicht zugesichert:** dass ein Nachbau auf einem anderen Rechner dieselben Bytes der DLL ergibt (nie verglichen).

Vorbereitet am 13.12.2026 unter einem Teststopp: **nichts davon ist gelaufen**, auch die geänderten Skripte nicht. Vor einem öffentlichen Feed fehlt noch der Name des Rechteinhabers in `NOTICE.md` (die Markierungszeile dort sperrt `package.py --origin`); Rest in [VEROEFFENTLICHUNG.md](VEROEFFENTLICHUNG.md).

## Installation und Updates über GitHub (eingerichtet, noch kein Release)

**Es gibt noch kein installierbares Release.** Dieser Stand ist ungetestet; die Adresse unten antwortet bis zum ersten Release mit 404.

- **Repository für Jellyfin** (Übersicht › Plugins › Repositories): `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/latest/download/manifest.json`. Die Adresse bleibt für alle künftigen Versionen gleich.
- **Jede Version** liegt als eigenes Release unter `https://github.com/KaterBeratung/Jellycloud-Plugin/releases/tag/v<Version>` mit `Jellycloud_<Version>.zip`, dem Quelltext genau dieser Version (`Jellycloud-source_<Version>.zip`), `manifest.json`, `SHA256SUMS` und `SHA256SUMS.sig`. Ältere Versionen bleiben dort unverändert liegen und im Manifest gelistet.
- **Signatur:** `SHA256SUMS` jedes Release ist mit dem Schlüssel [jellycloud-plugin-signing.pub.pem](jellycloud-plugin-signing.pub.pem) signiert (ECDSA P-256). SHA-256 über den DER-kodierten öffentlichen Schlüssel: `40d0a1a21653e5edd29ab4996e340ec6e1fd5ad290f57040fe9dc18e6bdac688`. Prüfen: `openssl dgst -sha256 -verify jellycloud-plugin-signing.pub.pem -signature SHA256SUMS.sig SHA256SUMS`, dann `shasum -a 256 -c SHA256SUMS`. Eine zweite, von GitHub unabhängige Fundstelle des Fingerabdrucks gibt es noch nicht.
- Ablauf einer Veröffentlichung, Schlüsselverwaltung, Update und Zurückgehen: [VEROEFFENTLICHUNG.md](VEROEFFENTLICHUNG.md).

## 0.6.0.0 · Einzelheiten der Statistik, Warteschlange von Radarr und Sonarr, Live-Aktivitäten (lokal, nie gebaut, nie gelaufen)

Geschrieben am 13.12.2026 unter einem Teststopp: **nicht übersetzt, nicht geprüft, auf keinem Server installiert.** Alles Neue ist aus, bis ein Administrator es einschaltet. Datenbankschema 6: vor dem Update Datenbank und `keys` gemeinsam sichern, ein älteres Plugin öffnet Schema 6 nicht.

- **Einzelheiten der Statistik (zweite Zustimmung).** Nur für Konten, die zusätzlich zustimmen (`Detail` in `PUT me/statistics/consent`, dazu `HistoryDays` 7 bis höchstens die Aufbewahrung): je Wiedergabe Titel, Serie, Staffel und Folge, Name von Gerät und Client, Wiedergabeart (`directPlay`, `directStream`, `transcode`, `unknown`; die ungünstigste während der Wiedergabe gilt) und gespielte Sekunden. `GET me/statistics` nennt dazu `Detail`, `HistoryDays` und `History`. Zurücknehmen der zweiten Zustimmung löscht den Verlauf, die Summen bleiben; Zurücknehmen der ersten löscht alles. Administratoren lesen nichts davon. Merkmal `statisticsDetail`.
- **Warteschlange von Radarr und Sonarr (Option `EnableArrApi`, braucht `EnableArr`).** Ein Administrator speichert je Dienst Adresse und API-Schlüssel (`PUT /Jellycloud/v1/admin/arr-connections/{radarr|sonarr}` mit `Address` und `ApiKey`, `DELETE` entfernt beides). HTTPS überall; HTTP nur zu Loopback, privaten Adressen und Rechnernamen ohne Punkt (Containername). Keine Zugangsdaten in der Adresse, keine Weiterleitungen. Der Schlüssel liegt mit Data Protection verschlüsselt in `arr_connections` und wird von keiner Schnittstelle zurückgegeben, auch nicht an Administratoren. Das Plugin **liest nur**: einmal je Minute `GET /api/v3/queue` (eine Seite, höchstens 200 Einträge, `includeMovie` bzw. `includeSeries`), einmal je Stunde `GET /api/v3/system/status` für die Version; nach Fehlern mit wachsendem Abstand bis zu einer Stunde. Gespeichert wird je Download Dienst, TMDB-Nummer, Titel, Zustand (`queued`, `downloading`, `importing`, `attention`) und Prozent; was die Warteschlange verlässt, verschwindet auch hier, spätestens nach einem Tag. `GET admin/arr-connections` zeigt Verbindungen (ohne Schlüssel), Warteschlange und Zahl der Live-Aktivitäten.
- **Fortschritt für den Anfragenden.** `GET /Jellycloud/v1/me/requests/{movie|tv}/{tmdb}/progress` antwortet nur dem Konto, das den Titel in den letzten 30 Tagen über Seerr angefragt hat (sonst 404): `State`, `Percent`, `Updated`, oder 204 ohne bekannten Stand. Mehrere Downloads einer Serie werden zusammengefasst. Merkmal `requestProgress`.
- **Live-Aktivitäten (Option `EnableActivities`, braucht `EnableArrApi` und `EnablePush`).** Die App startet die Aktivität selbst und übergibt das Push-Token **dieser einen** Aktivität: `PUT me/devices/{binding}/activities` mit `Media`, `Tmdb`, `Token` (hexadezimal, klein), `Expires` (höchstens acht Stunden voraus) und `Signature` des Geräteschlüssels über `Jellycloud.Activity.v1`, Bindungs-UUID, Token, Ablauf (vier Zeilen, LF). Nur für selbst angefragte Titel, nur mit gültiger Push-Freigabe des Geräts, höchstens fünf je Gerät. Token und Unterschrift liegen verschlüsselt in `activities` und verfallen mit dem Ablauf; `DELETE me/devices/{binding}/activities/{id}` meldet ab. Das Plugin sendet über den Push-Dienst (`POST /v1/activity`) nur Zustand und Prozent, nie einen Titel: den ersten Zustand sofort, einen Zustandswechsel frühestens nach 60 s, eine neue Prozentzahl frühestens nach 300 s, höchstens 60 Meldungen je Aktivität, und beendet sie beim Import, bei zurückgezogener Anfrage oder zwei Minuten vor dem Ablauf. Die Freigabe für normale Mitteilungen bleibt davon getrennt. Merkmal `serverActivities`.
- Schema 6 (`statistics_consent.detail`, `.history`, `statistics_plays`, `arr_connections`, `arr_queue`, `activities`).

Prüfung vorbereitet, **nicht gelaufen**: `dotnet run --project checks` (neu: Adressen und Schlüssel, verschlüsselte Ablage, Auswertung einer Warteschlangenseite, Zusammenfassung, Schritte einer Live-Aktivität, Ablehnung fremder und zu langer Freigaben) und `node checks/host.cjs` (erwartet 0.6.0.0 und Schema 6). 

**An Quellen belegt am 13.12.2026 (nur gelesen, nichts ausgeführt):**

- Jellyfin 12.4 (Pakete `Jellyfin.Controller` und `Jellyfin.Model` 12.4.0 im NuGet-Zwischenspeicher, XML-Dokumentation): `PlaybackProgressEventArgs.DeviceName`, `ClientName`, `Session`, `Users`, `IsPaused`; `SessionInfo.PlayState.PlayMethod`; `TranscodingInfo.IsVideoDirect`, `IsAudioDirect`; `ILibraryManager.ItemAdded`; `BaseItem.IsVisible(User)`; `Episode.Series`, `ParentIndexNumber`; `ProviderIdsExtensions.GetProviderId(…, MetadataProvider.Tmdb)`. Die Namen stimmen; das Verhalten im laufenden Server ist weiter ungeprüft.
- Radarr und Sonarr (Quelltext der Zweige `develop`, `QueueResource`, `TrackedDownloadState`, `WebhookSeries`): `size`, `sizeleft` (als veraltet markiert, weiter vorhanden), `status`, `trackedDownloadStatus`, `trackedDownloadState` (`downloading`, `importBlocked`, `importPending`, `importing`, `imported`, `failedPending`, `failed`, `ignored`), `downloadId`, `movie.tmdbId` und `series.tmdbId` mit `includeMovie` bzw. `includeSeries`; Connect-Ereignisse `Grab`, `Download`, `ManualInteractionRequired`. Keine Abweichung zu `ParseQueue` und `ParseArr` gefunden.
- Seerr (`../seerr`, Commit `7858b6e`): die Benachrichtigungsarten und der Webhook-Schlüssel `{{extra}}`; Einzelheiten im nächsten Abschnitt.
- Offen bleibt nur, was ein Lauf zeigen muss: dass der Push-Dienst Live-Aktivitäten zustellt (dort eigener Schalter, [Rollout](../jellycloud-relay/README.md)).

### Erste Folgen einer angefragten Serie und automatisch genehmigte Anfragen (13.12.2026, lokal, nie gebaut, nie gelaufen)

Seerr kennt **kein Ereignis** für „ein Teil ist da“: seine Liste endet bei `MEDIA_AVAILABLE`, und das kommt für eine Serie erst, wenn alle angefragten Staffeln verfügbar sind. Das Ereignis, das es tatsächlich gibt, ist Jellyfins eigenes: eine Folge ist in der Mediathek angekommen (`ItemAdded`).

- **Quelle:** eine nicht virtuelle Folge kommt an; über die TMDB-Nummer ihrer Serie sucht das Plugin offene Anfragen der letzten 30 Tage, die genau diese Staffel nennen.
- **Berechtigung:** nur das Konto, das über Seerr angefragt hat (aus dem unterschriebenen Webhook), nur wenn es existiert, nicht deaktiviert ist und die Folge sehen darf (`IsVisible`). Ein Konto, das diese Folge nicht sehen darf, bleibt „ungemeldet“, eine spätere sichtbare Folge zählt.
- **Nichts doppelt, nichts falsch:** höchstens eine Meldung je Anfrage (`requests.partial`). Die Meldung wartet zehn Minuten (Seerr sucht Jellyfin standardmäßig alle fünf Minuten ab); meldet Seerr in der Zeit die ganze Anfrage als verfügbar oder abgelehnt, wird die wartende Meldung gelöscht und die Anfrage geschlossen (`CloseRequest`). Ohne bekannte Staffeln meldet das Plugin **nie** (sonst käme „erste Folgen“ für eine Staffel, die schon da war).
- **Voraussetzung:** die Webhook-Vorlage enthält die Zeile `"{{extra}}": []` (das Dashboard zeigt sie jetzt); daraus liest das Plugin „Requested Seasons“. Ob der letzte Serien-Webhook sie enthielt, merkt es sich (`SeerrSeasons`) und nennt nur dann das Merkmal `firstEpisodesPush`. Braucht `EnablePush` und `EnableSeerr`, **nicht** `EnableLibrary`.
- **Nur auf Wunsch des Geräts:** Art `partial`, Regelbit 256 (`Rules` nimmt jetzt 0 bis 511). Anders als die übrigen Arten geht sie nur an Geräte, die das Bit ausdrücklich gesetzt haben: eine ältere App meldet erste Folgen selbst aus ihrem Abgleich und bekäme sie sonst zweimal.
- **Keine sofortige Zustellung:** frühestens zehn Minuten nach der ersten Folge, und nur, wenn Jellyfin die Datei schon eingelesen hat.
- **Grenzen:** legt Jellyfin die Mediathek neu an oder wird eine Datei unter anderem Pfad ersetzt, meldet Jellyfin die Folge erneut als hinzugefügt; die Meldung bleibt trotzdem bei einer je Anfrage. Kennt Jellyfin die TMDB-Nummer einer neuen Serie beim Eintreffen der Folge noch nicht, fragt das Plugin zehn Minuten lang jede Minute nach. Eine Serie, die in Jellyfin dauerhaft keine TMDB-Nummer hat, wird nicht gefunden: für sie gibt es an Geräten mit dem Regelbit **keine** Mitteilung „erste Folgen“ (die App schweigt dort, damit nichts doppelt kommt); „verfügbar“ kommt weiter über Seerr.
- **Fund, behoben:** `MEDIA_AUTO_APPROVED` (automatisch genehmigte Anfrage) kam bisher nie beim Merken an. Konten mit Auto-Genehmigung bekamen deshalb weder den Hinweis „braucht eine manuelle Aktion“ noch Fortschritt oder Live-Aktivität. Jetzt merkt sich das Plugin die Anfrage (ohne Mitteilung, Seerr schickt diese Art nur an Verwalter); in Seerr muss dafür der Typ „Anfrage automatisch genehmigt“ am Webhook angekreuzt sein.
- **Geändert:** Anfragen werden gemerkt, sobald `EnableSeerr` an ist (bisher nur mit `EnableArr`); nach „verfügbar“ oder „abgelehnt“ gibt es für diese Anfrage keinen Hinweis „fehlgeschlagen“ aus Radarr oder Sonarr mehr. Schema 6 (weiter unveröffentlicht) bekommt dafür `requests.seasons`, `.partial`, `.closed`.
- Prüfung vorbereitet, **nicht gelaufen**: `checks/Program.cs` (Staffeln lesen, einmal je Anfrage, Sichtbarkeit, Schließen, neue Anfrage danach, Staffel 14 trifft nicht Staffel 1 oder 4; seit dem 13.12. nachts auch: `partial` nur an Geräte mit dem Regelbit 256, ohne Regeln und mit 255 nichts).

### Seerr-Webhook: Vorlage und Typen (zum Kopieren)

Das Dashboard zeigt dieselbe Vorlage und die Adresse des eigenen Servers; hier steht sie, damit man sie ohne Dashboard nachlesen kann. Die Schlüssel sind am Quelltext von Seerr belegt (`server/lib/notifications/agents/webhook.ts`, Commit `7858b6e`), gesendet wurde damit seit der Ergänzung um `{{extra}}` noch nichts.

- **Wo:** Seerr › Einstellungen › Benachrichtigungen › Webhook, nur an der Seerr-Instanz, die zu diesem Jellyfin-Server gehört.
- **Webhook-URL:** `https://<Adresse des Jellyfin-Servers>/Jellycloud/v1/seerr` (nur HTTPS; über HTTP antwortet das Plugin mit 404).
- **Authorization-Header:** der im Dashboard einmal angezeigte Wert, vollständig mit `Bearer `. Der Server speichert nur einen Hash; nach „Schlüssel erneuern“ sofort in Seerr ersetzen.
- **JSON-Payload:**

```json
{
  "notification_type": "{{notification_type}}",
  "request_id": "{{request_id}}",
  "requestedBy_jellyfinUserId": "{{requestedBy_jellyfinUserId}}",
  "media_type": "{{media_type}}",
  "media_tmdbid": "{{media_tmdbid}}",
  "{{extra}}": []
}
```

- **Typen ankreuzen:** Anfrage wartet auf Genehmigung, Anfrage genehmigt, Anfrage automatisch genehmigt, Anfrage abgelehnt, Anfrage verfügbar, Verarbeitung fehlgeschlagen. Die Bezeichnungen sind sinngemäß (die Oberfläche von Seerr wurde dafür nicht angesehen); maßgeblich sind Seerrs Namen `MEDIA_PENDING`, `MEDIA_APPROVED`, `MEDIA_AUTO_APPROVED`, `MEDIA_DECLINED`, `MEDIA_AVAILABLE`, `MEDIA_FAILED`. Probleme und Kommentare gehören **nicht** hierher: sie laufen nur über den persönlichen Kanal der App.
- **Was die Zeilen bewirken:** ohne `requestedBy_jellyfinUserId` ordnet das Plugin nichts zu (400). `"{{extra}}": []` ist ein Schlüssel, kein Wert: Seerr ersetzt ihn durch `extra` mit den angefragten Staffeln; nur dann nennt das Plugin das Merkmal `firstEpisodesPush` und meldet „Erste Folgen verfügbar“. Ohne „automatisch genehmigt“ kennt das Plugin solche Anfragen nicht (kein Fortschritt, keine Live-Aktivität, keine ersten Folgen).
- **Nicht aufnehmen:** Titel, Namen, E-Mail-Adressen oder weitere Felder. Das Plugin liest nur die fünf Felder und `extra`; die Mitteilung trägt nie einen Titel.
- **Bestehende Server:** wer die Vorlage vor 0.6.0 eingetragen hat, ergänzt die letzte Zeile und kreuzt „automatisch genehmigt“ an. Bis dahin bleibt alles wie bisher, „Erste Folgen“ kommt dann aus dem Abgleich der App.

### Installieren, aktualisieren, zurückgehen mit `install.py` (vorbereitet, nie gelaufen)

`python3 install.py FEED --plugin-folder … --data-folder … --backups … --server-stopped` prüft den Feed-Ordner mit `verify.py`, sichert DLL, `installation.db` und `keys` in einen neuen Ordner (nur für das Serverkonto lesbar), vergleicht die Kopie und ersetzt erst dann die DLL in einem Schritt. Datenbank und Schlüssel fasst das Skript nicht an, die Migration macht das Plugin beim Start. `--rollback SICHERUNG` legt DLL, Datenbank und Schlüssel zurück und sichert vorher den jetzigen Stand. Das Skript spricht mit keinem Server und keinem Netz; die Ordner nennt man selbst (es rät keine Pfade).

`verify.py` prüft zusätzlich: alle Versionen unter einer HTTPS-Adresse (oder jede unter ihrem eigenen Verzeichnis `…/v<Version>` derselben Adresse, wie bei GitHub Releases), ältere ZIPs im Ordner gegen das Manifest, mit `--previous VERÖFFENTLICHTES_MANIFEST`, dass keine veröffentlichte Version fehlt oder andere Bytes bekommen hat und die neueste nicht älter ist, mit `--installed PLUGIN_ORDNER`, dass der Server genau die geprüfte DLL lädt. `package.py --origin …` weigert sich, ein vorhandenes ZIP derselben Version mit anderen Bytes zu überschreiben.

Seit der Festlegung der Lizenz (13.12., siehe „Lizenz und Quelltext“ oben) enthält jedes ZIP `LICENSE` und `NOTICE.md` neben der DLL; `package.py --license DATEI` bleibt für ältere Aufrufe erlaubt, die Datei muss dann derselbe Text sein. `verify.py` lässt nur die DLL mit diesen beiden Dateien zu (ältere lokale ZIPs nur mit DLL weiterhin), prüft den Lizenztext an seiner Prüfsumme und das Quelltextarchiv; in einem Ordner `release` sind Lizenz, Hinweise und Quelltextarchiv Pflicht, sonst mit `--require-license` und `--require-source`. `install.py` schreibt weiter nur die DLL in den Plugin-Ordner; wer einen Feed-Ordner von Hand lädt, lädt alle Dateien aus `SHA256SUMS`, auch das Quelltextarchiv. Nie gelaufen.

Seit dem 13.12.2026 stehen die Adresse des Feeds (GitHub Releases, Abschnitt „Installation und Updates über GitHub“) und der Signaturschlüssel fest. Für ein erstes Release fehlen weiter: der Name des Rechteinhabers für `NOTICE.md`, die zweite Fundstelle des Fingerabdrucks, der veröffentlichte Datenschutztext und die Prüfungen. Das lokale Manifest trägt weiter die Platzhalteradresse `https://local.invalid`. Ablauf, Schlüsselverwaltung, Installations- und Updateweg und die Checkliste: [VEROEFFENTLICHUNG.md](VEROEFFENTLICHUNG.md).

## 0.5.0.0 · Persönliche Statistik (lokal, nicht veröffentlicht, im Jellyfin-Host noch nicht geprüft)

- **Persönliche Statistik (Standard aus).** Mit der Dashboard-Option `EnableStatistics` und nur über HTTPS. Gezählt wird ausschließlich für Konten, die in der App zugestimmt haben (`PUT /Jellycloud/v1/me/statistics/consent` mit `Granted` und `RetentionDays`). Gespeichert werden Summen je Tag (UTC) und Art (Film, Folge): gespielte Sekunden und Zahl der Wiedergaben. Kein Titel, kein Gerät, keine Uhrzeit. Gespielte Zeit zählt zwischen zwei Fortschrittsmeldungen von Jellyfin, pausierte Zeit nicht, eine Lücke höchstens mit 30 s; Wiedergaben unter 30 s zählen nicht.
- **Aufbewahrung.** Das Dashboard nennt die Obergrenze (`StatisticsRetentionDays`, 7 bis 730 Tage, Standard 90). Jedes Konto kann kürzer wählen. Ältere Summen löscht das Plugin stündlich und zeigt sie sofort nicht mehr.
- **Lesen und Löschen.** `GET /Jellycloud/v1/me/statistics` liefert `Consent`, `RetentionDays`, `MaxRetentionDays` und `Days` (`Day` als Datum, `Kind`, `Seconds`, `Plays`). Die Zustimmung zurückzunehmen löscht die Summen. `DELETE /Jellycloud/v1/me/statistics` löscht auch dann, wenn die Option am Server aus ist. Gelöschte Jellyfin-Konten verlieren ihre Daten mit dem stündlichen Aufräumen. Für Administratoren gibt es keinen Weg, die Statistik eines Kontos zu lesen.
- **Radarr und Sonarr (Standard aus).** Mit der Dashboard-Option `EnableArr` und nur über HTTPS nimmt das Plugin Connect-Webhooks an: `POST /Jellycloud/v1/arr/radarr` und `/arr/sonarr`, Kopfzeile `Authorization` mit einem eigenen Schlüssel (`POST /Jellycloud/v1/admin/arr-key`, getrennt vom Seerr-Schlüssel, gespeichert nur als Hash). Ausgewertet werden `Grab` (wird geladen), `Download` (importiert) und `ManualInteractionRequired` (braucht eine manuelle Aktion), jeweils nur mit TMDB-Nummer (`movie.tmdbId`, `series.tmdbId`). Alles andere wird mit 204 verworfen. Das Plugin ruft Radarr und Sonarr nie selbst auf und speichert keinen API-Schlüssel dieser Dienste. Den letzten Stand je Titel sehen nur Administratoren (`GET /Jellycloud/v1/admin/arr`, im Dashboard), er wird nach 14 Tagen gelöscht.
- **Wer benachrichtigt wird.** Nur das Konto, das den Titel in den letzten 30 Tagen über Seerr angefragt hat (das Plugin merkt sich dafür aus dem Seerr-Webhook Konto, Art und TMDB-Nummer), und nur bei „braucht eine manuelle Aktion“: höchstens eine Mitteilung je Titel und Tag mit dem vorhandenen Text „Eine Anfrage konnte nicht verarbeitet werden.“ und der Regel „fehlgeschlagen“ des Geräts. Dafür müssen Push und Seerr im Dashboard an sein. „Importiert“ löst nichts aus: das melden schon Jellyfin und Seerr. Der Push-Dienst bleibt unverändert, es gibt keine neue Art von Mitteilung.
- Schema 5 (`statistics_consent`, `statistics`, `requests`, `arr_events`), Merkmal `statistics`.

Prüfung: `dotnet run --project checks` (Zustimmung, Summen, Grenzen, Aufbewahrung je Konto und Obergrenze, Löschen, Uhr mit Pause und Lücke; Radarr/Sonarr: Auswertung der Ereignisse, Zuordnung zum Anfragenden, Alter, Löschen). Die Meldungen der Wiedergabe von Jellyfin (`ISessionManager`) sind nur übersetzt, nicht im laufenden Server geprüft. Die Felder der Webhooks folgen der Dokumentation von Radarr v5 und Sonarr v4; gegen laufende Instanzen ist nichts geprüft.

## 0.4.0.0 · Widerruf ohne Sitzung, Regeln, Zustand der Zustellung, Einstellungen (lokal, nicht veröffentlicht)

Lokal gebaut und geprüft am 13.12.2026, auf keinem echten Server installiert. Datenbankschema 4: vor dem Update Datenbank und `keys` gemeinsam sichern. Ein älteres Plugin öffnet Schema 4 nicht, ein Downgrade braucht diese Sicherung.

- **Widerruf ohne Sitzung.** `POST /Jellycloud/v1/devices/{binding}/revoke` mit `Signature` (64 Byte P1363, Base64) über die drei ASCII-Zeilen `Jellycloud.Revoke.v1`, Installations-UUID, Bindungs-UUID (klein, LF, kein Zeilenumbruch am Ende). Nur über HTTPS, ohne Anmeldung, unterschrieben mit dem Geräteschlüssel der Kopplung. Der Weg kann nur genau diese Kopplung löschen und ist beliebig wiederholbar. Die Antwort ist immer 204 und verrät nicht, ob es die Kopplung gab. Jellycloud ab Build 130 unterschreibt den Widerruf vor dem Abmelden oder Entfernen eines Profils, bewahrt ihn im Schlüsselbund auf und wiederholt ihn, bis der Server ihn bestätigt (höchstens 45 Tage). Merkmal `deviceRevocation`.
- **Erloschene Freigabe.** Antwortet der Push-Dienst mit 410, löscht das Plugin die Freigabe dieses Geräts und seine wartenden Aufträge. `GET me/devices` und `admin/devices` nennen je Gerät `PushUntil` (Unix-Sekunden, 0 ohne Freigabe). Die App gleicht das alle sechs Stunden ab und erneuert eine erloschene Freigabe, statt sie bis zu drei Wochen für aktiv zu halten.
- **Gelöschte Konten.** Stündlich entfernt das Plugin Kopplungen, Freigaben und gespeicherte Einstellungen von Jellyfin-Konten, die es nicht mehr gibt.
- **Große Bibliotheksscans.** Je Gerät höchstens fünf Bibliotheksmeldungen in zehn Minuten und zwanzig in sechs Stunden. Seerr-Meldungen und der Test zählen nicht mit. Das schützt das Tageskontingent von Workers Free und FCM Spark.
- **Regeln je Gerät.** `PUT /Jellycloud/v1/me/devices/{binding}/rules` mit `Mask` (0 bis 255): 1 verfügbar, 2 genehmigt, 4 abgelehnt, 8 fehlgeschlagen, 16 neue Anfrage, 32 Film, 64 Serie, 128 Folgen. Ohne Angabe gilt alles. Die App meldet die Auswahl aus Einstellungen → Mitteilungen. Merkmal `pushRules`.
- **Zustand der Zustellung.** `GET /Jellycloud/v1/admin/health` nur für Administratoren: Zahl der Geräte, Geräte mit Freigabe, wartende Aufträge, Alter des ältesten, Ergebnisse der letzten 24 Stunden nach Art, letzte Antwort des Push-Dienstes, laufende Pause. Keine Konten, Geräte, Titel oder Adressen. Das Dashboard zeigt die Zeile unter „Zustellung“.
- **Einstellungen (Standard aus).** Mit der Dashboard-Option `EnableSettings` und nur über HTTPS: `GET`, `PUT`, `DELETE /Jellycloud/v1/me/settings/1`. `PUT` trägt `Revision` (zuletzt gesehener Stand, 0 für „noch nichts“), `Operation` (UUID des Schreibversuchs) und `Body` (JSON-Objekt, höchstens 32 KB). Passt die Revision nicht, antwortet der Server mit 409 und dem aktuellen Stand, das Gerät führt zusammen und schreibt erneut. Ein wiederholter Versuch mit derselben `Operation` und demselben Inhalt gilt als gespeichert. Je Konto getrennt. Merkmal `settingsSync`, `SettingsSchemas` nennt `[1]`. **Die App nutzt diesen Speicher noch nicht**, die Zusammenführung ist dort als geprüfter Baustein vorbereitet.

Prüfungen: `dotnet run --project checks` (Schema, Trennung der Konten, Widerruf, Regeln, Begrenzung, Ablauf, Einstellungen) und im isolierten Jellyfin 12.4 auf dem Mac `node checks/host.cjs` aus dem Laborordner (Migration 3 → 4 mit unveränderter Installation, HTTPS-Pflicht, Widerruf mit fremdem und eigenem Schlüssel, Regeln, Diagnose, Einstellungen). Push blieb dabei aus, an den Push-Dienst ging nichts.

### Paket prüfen, aktualisieren, zurückgehen

1. `python3 package.py` baut das ZIP reproduzierbar (dieselbe DLL ergibt dieselben Bytes) und behält ältere Versionen im Manifest, deren ZIP im Ordner bleibt und in `SHA256SUMS` steht.
2. `python3 verify.py dist/12.4.0.0/local` prüft Prüfsummen, Manifest, Inhalt des ZIP und die Version der DLL. Für ein signiertes Paket `--public-key PUBLIC.pem`, dann ist die Signatur Pflicht. Ein Ordner `release` mit Platzhalteradresse fällt durch.
3. Aktualisieren: Server stoppen, Datenbank und `keys` sichern, DLL ersetzen, starten, im Dashboard Version und „Zustellung“ ansehen.
4. Zurückgehen: Server stoppen, vorherige DLL und die Sicherung von Datenbank und `keys` von vor dem Update zurücklegen, starten. Kopplungen, die danach entstanden sind, gehen dabei verloren.

Der Probelauf mit Signatur lief mit einem Wegwerf-Schlüssel außerhalb des Projekts (gültig, falscher Schlüssel und verändertes ZIP abgewiesen). Der echte Schlüssel ist seit dem 13.12.2026 angelegt (mit ihm wurde noch nichts signiert); für eine Veröffentlichung fehlen weiter der Name des Rechteinhabers und der veröffentlichte Datenschutztext.

## Pilot mit Build 125

Der Relay ist für den freigegebenen iPad-Test erreichbar. Für Servermeldungen nur Plugin 0.3.0.1 mit Build 125 oder neuer verwenden. Die Adresse in 0.3.0.0 und Build 124 wurde freigegeben. Dort keine Tests oder Anmeldungen starten. Der einmalige Test in der App benötigt kein Plugin. Er prüft weder die Ereignisquelle noch die Serverinstallation. Der isolierte Jellyfin-12.4-Test mit Seerr wurde vor dem Adresswechsel durchgeführt.

## Einrichtung für den Pilotbetrieb

1. Serverdaten und Schlüssel sichern. ZIP wie unten beschrieben prüfen und installieren. Keine zweite Kopie einer älteren DLL geladen lassen.
2. Im Dashboard Erkennung und neue HTTPS-Kopplungen aktivieren. Bei einem Proxy nur diesem vertrauen. Unter Einstellungen → Konto das Plugin erneut prüfen und das Gerät je Profil koppeln.
3. Erst bei erreichbarem Relay „Push für gekoppelte Geräte zulassen“ speichern und in der App unter „Gekoppelte Geräte“ aktivieren. Bibliotheksmeldungen erst nach Abschluss des Erstscans einschalten. Neue Filme, Serien und Folgen werden vor dem Versand auf Sichtbarkeit geprüft, Folgen zeitlich gruppiert.
4. Nur für die zugehörige Seerr-Instanz die Seerr-Option speichern. Über HTTPS einen Webhook-Schlüssel erzeugen, die angezeigte URL und JSON-Vorlage unter Seerr → Benachrichtigungen → Webhook eintragen und den einmal angezeigten Wert als Authorization-Header setzen. Test senden. Nach Rotation den Wert sofort ersetzen. Der Server speichert einen Hash. Nur Anfragen mit passender Jellyfin-ID des Antragstellers werden zugeordnet. Keine Zuordnung per Name oder E-Mail.

Das Plugin schützt die Berechtigung mit Data Protection. Es speichert Aufträge bis zu sechs Stunden und abgeschlossene Aufträge für Verweise bis sieben Tage nach Ablauf. Bei temporären Fehlern folgen begrenzte Wiederholungen mit wachsendem Abstand. HTTP 429 oder 404 pausiert den Versand. Bei Verlust des Geräts die Kopplung im Dashboard entfernen. Die Prüfung mit echtem Seerr-Webhook-Code umfasste neue, genehmigte, abgelehnte, fehlgeschlagene und verfügbare Anfragen sowie Duplikate. Die produktive Seerr-Instanz wurde nicht geändert.

## Lokales Paket

Im Projektordner mit .NET 10 im PATH und Python ab 3.9 `python3 package.py` ausführen. Das Skript nutzt die gesperrten NuGet-Abhängigkeiten und erstellt unter `dist/12.4.0.0/local` das ZIP mit der DLL, `LICENSE` und `NOTICE.md`, das Quelltextarchiv, ein Muster-Manifest mit nicht erreichbarer Adresse und SHA256SUMS. Jellyfin stellt die Serverbibliotheken und SQLite zur Laufzeit. Keine Kopien der Hostbibliotheken installieren.

Den Server stoppen, die DLL in einen eigenen Ordner unter dem Plugin-Verzeichnis extrahieren, neu starten und im Dashboard die Jellycloud-Konfiguration öffnen. Die Erkennung ist abschaltbar. In der App unter Einstellungen → Konto erneut prüfen. Zum Entfernen nach der Sicherung im Dashboard deinstallieren, neu starten und zurückgebliebene Daten gemäß Löschentscheidung behandeln.

## Schnittstellen und Daten

- `GET /Jellycloud/v1/capabilities` verlangt eine Benutzersitzung. API-Schlüssel und leere Benutzerkennungen sind gesperrt. Abgeschaltete Erkennung ergibt 404. Das Schema steht in `capabilities.schema.json`. Unbekannte Felder und neue Funktionen dürfen ältere Clients ignorieren.
- `GET /Jellycloud/v1/admin/status` erfordert die Jellyfin-Administratorrichtlinie. Die Konfiguration nutzt Jellyfins integrierte Plugin-Verwaltung.
- Der erste Abruf erzeugt im Datenordner `installation.db` mit Schema 4 (bis 0.3: Schema 3) und eine zufällige P-256-Identität. Der Fingerabdruck ist SHA-256 über den öffentlichen DER-SPKI. Ein Fingerabdruck allein autorisiert keinen Versand. Bei unbekanntem Schema oder fehlendem Entschlüsselungsschlüssel antwortet die Diagnose mit 503.
- ASP.NET Data Protection verwendet das Unterverzeichnis `keys`. Ohne Betriebssystemschutz können die Schlüsseldateien im Klartext vorliegen. Nur dem Serverkonto Zugriff geben, Verzeichnis getrennt und verschlüsselt sichern. Datenbank und passenden Schlüsselbestand zusammen wiederherstellen. Keine Kopie auf mehreren aktiven Servern einsetzen.

## Spätere Veröffentlichung

`python3 package.py --origin HTTPS_VERZEICHNIS --signing-key EXTERNE_PEM_DATEI` erzeugt unter `dist/12.4.0.0/release` zusätzlich eine getrennte OpenSSL-Signatur (für GitHub Releases mit `{version}` in der Adresse und eigenem Ausgabeordner je Version, genauer Aufruf in [VEROEFFENTLICHUNG.md](VEROEFFENTLICHUNG.md), Abschnitt 3.2). Nur nach erfolgreichem Abschluss weiterarbeiten. Im Ausgabeordner mit `openssl dgst -sha256 -verify PUBLIC.pem -signature SHA256SUMS.sig SHA256SUMS` und `shasum -a 256 -c SHA256SUMS` prüfen. Der MD5-Wert im Manifest dient Jellyfins Paketabgleich. Die zusätzliche Signatur muss separat geprüft werden. Keine automatische Veröffentlichung. Vor Freigabe Rechteinhaber in `NOTICE.md`, öffentlich verifizierbaren Schlüssel, ältere Feed-Versionen, signiertes Tag, Wiederherstellung und Updatepfad klären.

## 0.2.1.0 · Öffentlicher Installationsschlüssel

Die Erkennung liefert zusätzlich PluginPublicKey als Base64-kodierten DER-SPKI. Die App prüft den SHA-256-Fingerabdruck gegen ihre lokale Kopplung. Private Schlüssel und FCM-Ziele werden über diese Route nicht ausgegeben. Datenbankschema 2 bleibt unverändert.

## 0.2.0.0 · Lokale Kopplung

Das Dashboard erlaubt neue Kopplungen erst nach Aktivierung von Erkennung und „Neue Gerätekopplungen über HTTPS zulassen“. Bei einem Reverse Proxy muss Jellyfin die Anfrage über die korrekt konfigurierte Liste vertrauenswürdiger Proxys als HTTPS erkennen. Das Plugin wertet weitergeleitete Header nicht selbst aus. In Jellycloud unter Einstellungen → Konto das Plugin erneut prüfen, Gekoppelte Geräte öffnen und das eigene Gerät koppeln. Die Anzeige verwendet eine kurze Bindungs-ID und das Registrierungsdatum. Die vollständige Benutzer-ID ist im Admin-Dashboard sichtbar.

- Alle Geräte-Endpunkte verlangen HTTPS und eine angemeldete Jellyfin-Benutzersitzung. Der Server bezieht das Konto aus den Claims. Die App akzeptiert keine HTTP-Weiterleitung bei der Kopplung.
- POST `/Jellycloud/v1/me/devices/challenge` mit `PublicKey` (P-256, Base64 über DER-SPKI). Das Plugin liefert BindingId, InstallationId, PluginPublicKey, ExpiresAt (Unix-Sekunden) und Message (Base64). Maximal vier offene Anfragen und insgesamt 32 Einträge je Benutzer. Abgelaufene Aufgaben gelten sofort als ungültig und werden bei der nächsten Anforderung bereinigt.
- Message besteht aus acht ASCII-Zeilen mit LF ohne abschließenden Zeilenumbruch. Die Reihenfolge ist Jellycloud.Device.v1, Installations-UUID, SHA-256 des Plugin-SPKI, Benutzer-UUID ohne Bindestriche, Bindungs-UUID, SHA-256 des Geräte-SPKI, Ablaufzeit und 32 zufällige Bytes. UUIDs und Hexwerte klein schreiben. Der Client prüft alle Felder vor der Signatur.
- PUT `/Jellycloud/v1/me/devices/{binding}` mit `Signature` (ECDSA SHA-256, Base64 über 64 Byte P1363). Das Plugin bindet die Nachricht an die Sitzung und verbraucht sie atomar. Datenbankschema 2 erhält die alte Installationsidentität. Vor dem Update sichern. Für ein Downgrade auf 0.1 die dazugehörige Sicherung wiederherstellen.
- GET `/Jellycloud/v1/me/devices` zeigt eigene bestätigte Bindungen. DELETE mit angehängter Bindungs-UUID entfernt auch unbestätigte Einträge. Administratoren können über `/Jellycloud/v1/admin/devices` alle Bindungen verwalten. Widerruf bleibt serverseitig auch bei deaktivierter Neukopplung möglich.
- Bei verlorener PUT-Antwort die Liste neu laden. Einen lokal gespeicherten, unbestätigten Eintrag vor dem nächsten Versuch entfernen. Nach Offline-Abmeldung können serverseitig Einträge verbleiben. Der Administrator kann sie löschen. Ein geänderter Installationsschlüssel blockiert die bestehende Kopplung. Der Wiederherstellungsdialog dafür steht noch aus.

Die lokale Kopplung allein belegt ausschließlich Besitz des lokalen Schlüssels. Keine Zustellberechtigung, keine FCM-Token und keine Benachrichtigungen. Vor Freigabe müssen Widerruf bei Netzverlust und Tokenwechsel separat abgesichert sein.

Die kleine lokale Prüfung mit `dotnet run --project checks` nutzt eine temporäre SQLite-Datenbank. Sie umfasst Migration, Signatur, Benutzer- und Sitzungstrennung, Ablauf, Wiederholung, Begrenzung und Entfernung. Ein laufender Jellyfin-Host ist separat zu prüfen.

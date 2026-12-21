# Vaultune

**Jellyfin 12.4 preview.** Vaultune ist ein Jellyfin-Plugin zur Verwaltung externer Musikquellen mit expliziter Freigabe von Änderungen. Dies ist ein **eingeschränkter, noch nicht auf einem Jellyfin-Server verifizierter Zwischenstand**, keine produktionsreife Umsetzung von [AGENTS.md](AGENTS.md).

**[INSTALL.md](INSTALL.md)** enthält ausschließlich die Installations- und Testschritte für diesen Zwischenstand.

## Was der Zwischenstand anbietet

| Bereich | Aktueller Stand |
|---|---|
| Jellyfin-Plugin | C#-Plugin für Jellyfin 12.4 / .NET 10 vorbereitet; Start noch nicht nachgewiesen |
| Administration | Konfigurationsseite, globale Aktivierung, Benutzerfreigaben und Quoten implementiert |
| Öffentliche Quellen | YouTube-Music- und SoundCloud-Playlistvorschau über `yt-dlp`, Verknüpfen und manuelle Änderungserkennung implementiert |
| Quellüberwachung | Wiederkehrende Quellenprüfung und ausstehende Änderungen in SQLite; kein stiller Musikimport |
| Benutzerkonten | Spotify OAuth/PKCE und Apple-Music-Tokenanbindung für **Metadaten** implementiert, aber nicht mit echten Accounts verifiziert |
| Playlists | Quellenliste, Titelvorschau, Metadatenvergleich mit Jellyfin und Mehrfachverknüpfung von Account-Playlists |
| Import | Öffentliche Audioimporte über `yt-dlp`/FFmpeg als **unverifizierte Funktion**, standardmäßig deaktiviert |
| Historie | Importverlauf und persistente Warteschlange implementiert, nicht end-to-end getestet |
| Benutzeroberfläche | Plugin-HTML-Seiten vorhanden; normale Benutzer-Navigation nicht nativ nachgewiesen |

## Was dieser Zwischenstand **nicht** verspricht

- Kein vollständiger Audioimport von Spotify oder Apple Music: Die offiziellen Anbindungen liefern hier Metadaten, keine geschützten Audiodateien.
- Keine vollständige Musikübertragung aus allen Diensten, keine fertige Bibliotheks-/Playlist-Synchronisierung nach `AGENTS.md`.
- Keine garantierte native Benutzermenü-Integration in Jellyfin Web, Smartphone- oder TV-Clients.
- Keine nachgewiesene Kompatibilität ohne erfolgreichen .NET-10-Build, Jellyfin-12.4-Starttest und Funktionsprüfung.

## Installation über Repository-URL

Der Quellcode enthält `manifest.json` mit `[]`. Das ist **absichtlich leer**, solange kein kompilierter und mindestens per Starttest geprüfter Release existiert. Ein Quellcodearchiv kann nicht als Jellyfin-Plugin installiert werden.

Nach erfolgreichem GitHub-Actions-Release wird die Datei automatisch um einen echten Release-Eintrag mit GitHub-Download-URL und MD5-Prüfsumme ergänzt. Dann kann in Jellyfin unter **Dashboard → Plugins → Repositories** diese URL verwendet werden:

`https://raw.githubusercontent.com/florianthepro/vaultune/main/manifest.json`

Das ist die gleiche Installationsart wie bei fertigen Jellyfin-Plugins. Der Funktionsumfang dieses Zwischenstands bleibt jedoch eingeschränkt. Siehe [INSTALL.md](INSTALL.md).

## Voraussetzungen für einen kontrollierten Test

- Jellyfin **12.4** auf einem **Testserver** und Administratorzugriff.
- GitHub Actions für Build und Veröffentlichung: .NET SDK **10**, Docker-Starttest gegen `jellyfin/jellyfin:12.4`.
- Für öffentliche Playlistvorschauen: serverseitig `yt-dlp`.
- Für **separat freizugebende** öffentliche Audioimporte: `yt-dlp`, `ffmpeg`, `ffprobe`, eine existierende beschreibbare **Test-Musikbibliothek**. Das Plugin installiert diese Werkzeuge nicht.
- Für Spotify-Metadaten: eigene Spotify-Developer-App, Client-ID und registrierte HTTPS-Callback-URL.
- Für Apple-Music-Metadaten: gültiger Developer Token und Music User Token; MusicKit-Tokenbeschaffung ist nicht integriert.

**Sicherheit:** Vaultune ist standardmäßig nicht für Benutzer und nicht für öffentliche Audioimporte freigeschaltet. Quellenprüfungen verändern keine Musikdateien. Account-Zugangsdaten werden mit ASP.NET Core Data Protection geschützt; der lokale Schlüsselordner ist separat zu sichern und gegen Fremdzugriff zu schützen. Bereits vorhandene, nicht verwaltete Dateien werden beim Import nicht überschrieben oder stillschweigend übernommen. Trotzdem nur mit Testdaten arbeiten.

## Brauche ich andere Jellyfin-Plugins?

Für den **Backendbetrieb** sind keine weiteren Jellyfin-Plugins vorgesehen. Ein eigener Menüpunkt für normale Benutzer in **Jellyfin Web** kann optional über [JavaScript Injector](https://github.com/n00bcodr/Jellyfin-JavaScript-Injector) und `integrations/jellyfin-web-navigation.js` versucht werden. Diese Integration ist **nicht verifiziert** und kein Ersatz für eine native Clientintegration. Ohne funktionierenden Menüpunkt ist die Bedienung für normale Benutzer derzeit nicht zuverlässig nachgewiesen. **File Transformation ist nicht als Pflichtabhängigkeit vorgesehen.**

## Projektdateien

- `Vaultune/`: Plugin, API, Services, SQLite und eingebettete HTML-Seiten.
- `integrations/`: optionale Web-Navigation.
- `tests/`: statische, Datenbank-, Medien- und Docker-Startprüfungen.
- `.github/workflows/build.yml`: Quellprüfungen, Release-Build und Starttest.
- `.github/workflows/release.yml`: Release-ZIP und Katalogeintrag **erst nach bestandenen Prüfungen**.
- `manifest.json`: Jellyfin-Katalog, bis zur Veröffentlichung leer.
- `AGENTS.md`: vollständige Zielspezifikation, nicht der zugesicherte Umfang dieses Zwischenstands.

**Qualitätsgrenze:** SQLite-, JavaScript-, Medien- und Strukturprüfungen wurden lokal ausgeführt. Der .NET-Build, Docker-Starttest, echte Dienstanmeldungen und Jellyfin-Integrationstests konnten hier mangels SDK und Docker nicht ausgeführt werden. Ein grüner GitHub-Starttest belegt nur, dass das Plugin geladen wurde, nicht die Fehlerfreiheit sämtlicher Funktionen.

# Vaultune Preview installieren und testen (Jellyfin 12.4)

> **Nur Testserver/Testbibliothek.** Der C#-Build und die Jellyfin-12.4-Integration wurden bisher **nicht erfolgreich nachgewiesen**. Diese Anleitung gilt **nur für die Preview-Funktionen**, nicht für den vollständigen Funktionsumfang aus `AGENTS.md`.

## 1. Einmalig: GitHub-Repository vorbereiten

1. Den **Inhalt** des ZIP-Unterordners `vaultune/` nach [`florianthepro/vaultune`](https://github.com/florianthepro/vaultune) auf `main` hochladen. `manifest.json`, `.github/`, `Vaultune/`, `tests/` und die beiden Markdown-Dateien müssen direkt im Repository-Stamm liegen.
2. In **GitHub → Settings → Actions → General** die Workflow-Schreibberechtigung (`GITHUB_TOKEN`: Contents write) erlauben. Der Release-Workflow muss `manifest.json` nach `main` zurückschreiben dürfen.
3. In **GitHub → Actions → Build and validate** einen **erfolgreichen Build** abwarten. Bei Fehlern **nicht** installieren.
4. Ein neues Git-Tag `v0.1.0.0` erstellen und pushen. Der Workflow **Vaultune Jellyfin 12.4 preview release** prüft erneut, startet Jellyfin 12.4 im Docker-Test, erstellt bei Erfolg die Plugin-ZIP als GitHub Release und ergänzt `manifest.json`.
5. Prüfen: [Releases](https://github.com/florianthepro/vaultune/releases) enthält `Vaultune_0.1.0.0.zip` und [manifest.json](https://raw.githubusercontent.com/florianthepro/vaultune/main/manifest.json) ist **nicht** mehr `[]`. Fehlt eines davon, ist **keine Installation möglich**.

## 2. Über die URL in Jellyfin installieren

1. **Jellyfin 12.4-Testserver → Dashboard → Plugins → Repositories → Add**.
2. Name: `Vaultune`.
3. Repository-URL:

   `https://raw.githubusercontent.com/florianthepro/vaultune/main/manifest.json`

4. Speichern → **Catalog** → **Vaultune** → **Install** → Jellyfin neu starten.
5. Unter **Plugins → Installed** den Status prüfen. Bei Startfehlern nicht auf einem Produktivserver weiterprobieren.

## 3. Nur diese Preview-Funktionen testen

1. Als Administrator **Dashboard → Plugins → Vaultune** öffnen und Vaultune aktivieren.
2. Einen **Testbenutzer** gezielt freischalten und `YouTubeMusic` oder `SoundCloud` erlauben. **Audioimporte deaktiviert lassen.**
3. Auf der Vaultune-Benutzerseite eine **öffentliche** Playlist mit **Inspect** ansehen, als Quelle verknüpfen und **Refresh** testen. Die Prüfung soll keine Musikdateien verändern.
4. Optional: Spotify- oder Apple-Music-Konto nur für **Metadaten/Playlistlisten** verbinden. Erforderliche Tokens/Callback-URL müssen zuvor bereitgestellt sein; die Anmeldung ist noch nicht live verifiziert.
5. Verlauf, Quellenliste und ausstehende Änderungen kontrollieren. **Keine Audioimporte oder Löschfunktionen** als nachweislich sicher voraussetzen.

## 4. Brauche ich weitere Plugins?

- **Für Backend und Admin-Konfiguration:** Nein, keine zusätzlichen Jellyfin-Plugins vorgesehen.
- **Für einen Menüpunkt bei normalen Benutzern:** Optional [JavaScript Injector](https://github.com/n00bcodr/Jellyfin-JavaScript-Injector) für Jellyfin 12 installieren und `integrations/jellyfin-web-navigation.js` als eigenes Skript hinterlegen. **Die Navigation ist experimentell und wurde nicht live getestet.** Ohne sie ist ein komfortabler Benutzereinstieg nicht garantiert.
- **File Transformation:** Nicht als Pflichtabhängigkeit vorgesehen.
- **Für reine Quellenvorschau:** `yt-dlp` muss auf dem Server vorhanden sein; das ist ein externes Programm, kein Jellyfin-Plugin.

## 5. Wenn Vaultune nicht erscheint

- **Nicht im Katalog:** `manifest.json` ist noch `[]`, der Release-Workflow ist fehlgeschlagen oder die Version passt nicht zu Jellyfin 12.4.
- **Installiert, aber lädt nicht:** Jellyfin-Startlogs und GitHub-Action-Ergebnis prüfen. Testserver unverändert wiederherstellen, bevor du weitere Änderungen machst.
- **Benutzer sieht keinen Menüpunkt:** Optionale JavaScript-Integration fehlt oder ist mit dem Webclient nicht kompatibel. Das ist eine bekannte Einschränkung dieses Zwischenstands.

**Wichtig:** Der Release-Workflow ist vorbereitet, aber noch nicht erfolgreich auf deinem GitHub-Repository ausgeführt worden. Erst nach dessen erfolgreichem Abschluss ist die Repository-URL als Installationsquelle nutzbar.

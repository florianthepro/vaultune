# Vaultune

**Status: development snapshot, not a production release.** This repository implements a subset of the [Vaultune specification](AGENTS.md). It has not been compiled or tested against a running Jellyfin server. Do not treat it as a finished plugin or deploy it to a library containing irreplaceable music.

Vaultune is intended to be a Jellyfin-native, confirmation-first music import and source monitoring plugin. The central rule is that source checks **never** silently change the library. The user must explicitly confirm each import or pending update.

## Requirements

| Component | Requirement | Notes |
|---|---|---|
| Jellyfin | Server 12.4 target (not yet verified) | NuGet Jellyfin.Controller and Jellyfin.Model 12.4.0. Server ABI must match. |
| Build | .NET SDK 10 | Restore and build with the commands below. |
| Playlist inspection | `yt-dlp` on server PATH | Public YouTube Music and SoundCloud playlist URLs only; more than 1000 entries are rejected rather than silently truncated. |
| Audio import | `yt-dlp`, `ffmpeg`, and `ffprobe` | Admin-installed tools. Vaultune does not install or update them. All three binaries are checked before imports. |
| Music storage | Existing absolute directory | Must be a configured Jellyfin music library path, writable by the Jellyfin service account. Filesystem root directories are rejected. The plugin does not create a Jellyfin library. |
| Access | Jellyfin login | Administrator must enable Vaultune for each user; default is disabled per user. |
| Public imports | Explicit admin opt-in | `EnablePublicImports` is **false by default**. |
| Accounts | Spotify and Apple Music | Metadata-only OAuth/token connectors implemented in source but not tested against live accounts. No protected-audio download. |

## Build

```bash
dotnet restore Vaultune/Vaultune.csproj
dotnet build Vaultune/Vaultune.csproj --configuration Release
```

A GitHub Actions workflow is included to compile on push, but no successful CI run is recorded in this archive. The current environment has no .NET SDK, so the DLL has **not** been produced or verified. Do not assume the source builds without fixes.

## Before using the plugin

1. Back up the test Jellyfin configuration, database, and test music library.
2. Install Jellyfin 10.11.5 and check the plugin's matching package versions.
3. Install `yt-dlp`, `ffmpeg`, and `ffprobe` **on the server**, with executables available to the Jellyfin service account. Confirm their versions and that they can access public playlists.
4. Configure an **existing absolute music-library directory**. Ensure Jellyfin can write to it. Do not point it at an unrelated folder or a shared root containing important files.
5. In the admin plugin page, enable the supported public-URL services, then enable Vaultune for a particular Jellyfin user ID.
6. Check the tool-status messages. Only then enable **public playlist audio imports** explicitly.
7. In the user page, inspect a public playlist URL before linking. Confirm an import only after reviewing the intended source and target library.
8. After importing, check the Jellyfin scan task and verify that the imported audio actually appears in the music library. A queued scan is **not** proof of completion.

**User navigation:** Jellyfin 10.11 does not expose a standard regular-user navigation extension for plugins. An optional `integrations/jellyfin-web-navigation.js` snippet is supplied for the community JavaScript Injector plugin. It adds a Vaultune link only after checking that the current Jellyfin user has Vaultune enabled. It is not automatically installed, has not been tested in a running Jellyfin web client, and the user page route may still require server-side routing adjustments. This is not a guaranteed native menu integration.

## Implemented functions

- Jellyfin plugin entry point, admin configuration, per-user enablement and permissions.
- SQLite records for sources, pending changes, audit history and import progress, including listing past import runs.
- Public YouTube Music and SoundCloud URL inspection through `yt-dlp`.
- One-time or ongoing source mode, manual refresh, scheduled change detection, pending updates and rejection.
- Comparison of added, removed and changed-metadata tracks.
- Administrator source creation, user settings, reset, status, audit and pending-update overview.
- Public playlist audio import into `<music-library>/Vaultune/<service>/<source-id>/` after explicit confirmation and successful preflight checks.
- Import retries are queued by the hosted worker; a per-user/service/track-ID SQLite match cache prevents re-downloading previously imported files that still exist. Imports for the same user are serialized to enforce a total-track quota. Existing non-empty files with matching generated filenames are skipped. Audio is staged under a unique temporary filename, tagged with title/artist/album/track using ffmpeg, verified as MP3 with ffprobe, then moved into place without overwrite.
- Attempt to queue Jellyfin's `RefreshLibrary` task after import.
- Tool checks for the currently supported public import pipeline (`yt-dlp`, `ffmpeg`, `ffprobe`), timeouts, limited preview concurrency, per-user import locks and basic failure reporting.
- Cleanup task for old history and pending updates.

## Fail-safe behavior

- **Default-deny:** Public imports are disabled until the administrator explicitly enables them.
- **Preflight:** User permissions, enabled services, `yt-dlp`, `ffmpeg`, and the target directory are checked before importing. Missing prerequisites produce a readable error, rather than triggering an installation.
- **No automatic library writes:** Scheduled checks only create pending changes. They do not download, move or delete audio.
- **No automatic deletion:** Removing a source or confirming a pending update does not delete existing audio. The configured removal policies are not yet implemented.
- **Encrypted credentials:** Spotify and Apple Music tokens are encrypted in SQLite using ASP.NET Core Data Protection. The key ring must be secured and backed up separately; operating-system encryption of key files is not guaranteed.
- **No silent overwrite:** The downloader uses `--no-overwrites`; finished files are moved into place with overwrite disabled. Existing non-empty generated files are skipped. This is not full content-based duplicate detection.
- **Permission revocation:** Before each track, the worker checks that the user, service, import feature and linked source remain enabled. Revoking access stops the remaining import.
- **Partial failure:** Failed tracks are counted; imports can return `partial`. A pending update is not marked confirmed after a partial import. Pending updates are checked against the latest source IDs before confirmation to reject stale changes.
- **Server restart:** Confirmed one-time public playlist imports and their approved track snapshots are queued in SQLite and processed by a hosted background worker. The worker uses the approved snapshot rather than silently importing a newer version of the playlist. Jobs still marked `running` after a restart are returned to `queued` and retried, skipping known files. This behavior has not been validated on a live Jellyfin server. Do not assume every partial file is valid.
- **Limited scope:** Imports currently use public playlist URLs and MP3 output only. There is no DRM bypass or private-account import implementation.

## Known limitations and outstanding specification requirements

| Requirement from AGENTS.md | Status |
|---|---|
| Spotify PKCE OAuth, Apple Music token connection, account management | Implemented in source, not tested against live service accounts; administrator must configure Spotify Client ID and callback URI |
| Browsing Spotify/Apple Music playlists and tracks | Implemented in source, not tested against live accounts; albums and full-library transfer not implemented |
| Public YouTube Music/SoundCloud playlist preview | Implemented in source, not integration-tested |
| Public playlist MP3 import | Implemented in source, not integration-tested |
| Jellyfin metadata matching (exact and unambiguous title/artist) | Implemented in source, not compiled or Jellyfin-tested; MusicBrainz enrichment and full fuzzy matching not implemented |
| MP3 ID3v2 tagging | Implemented in source via ffmpeg; local ffmpeg/ffprobe command test passed, not Jellyfin-tested |
| Vorbis/MP4 tagging and Picard-style paths | Not implemented |
| Scan completion and item recognition verification | Not implemented |
| Restart-safe hosted worker and one-time import resume | Implemented in source, not Jellyfin-tested; pending-update confirmations still run inline |
| Source, per-playlist and total-track quotas | Implemented in source; quota and concurrency integration tests still needed |
| Multi-playlist bulk imports and rate-limit backoff | Not implemented |
| Per-track update actions, delete/local-only/admin-store removal | Not implemented; existing files are kept |
| Encrypted account credentials | Implemented using ASP.NET Core Data Protection with persistent local key ring; requires strict filesystem permissions and secure backup of keys |
| Jellyfin user-menu integration | Optional JavaScript Injector snippet provided; not validated and not native |
| Notifications and live progress streaming | Not implemented |
| End-to-end tests against a live Jellyfin server | Not performed |

**This is not the final product described in `AGENTS.md`.** In particular, do not use it for automatic or production music-library management.

The admin configuration page exposes source, playlist and per-user track limits, history retention, monitoring and the import opt-in. These controls have not been tested in a running Jellyfin UI.

## Available checks

```bash
python tests/check_source.py
python tests/check_package.py
sh tests/check_media_pipeline.sh
```

The checks validate JavaScript syntax with Node.js, SQLite schema/foreign keys and simple operations, embedded resources, manifest consistency and authorization markers. They are **not** substitutes for a C# build, security review, or Jellyfin integration tests.

## Repository files

- `AGENTS.md`: complete product requirements and acceptance criteria.
- `Vaultune/`: C# plugin code and embedded HTML pages.
- `meta.json`, `build.yaml`: plugin metadata.
- `.github/workflows/build.yml`: automated .NET build definition.
- `tests/`: available source/schema checks.

**Local media pipeline check:** A generated 1-second MP3 test file was tagged with `ffmpeg` and inspected with `ffprobe`. Codec, title, artist, album and track were present. This is a command-line check, not an end-to-end plugin test.

## Connected accounts (not yet integration-tested)

**Spotify:** Create a Spotify Developer app, configure its Client ID in the admin page, and register the exact HTTPS redirect URI `https://YOUR-JELLYFIN-HOST/Vaultune/Accounts/Spotify/Callback` in Spotify's developer dashboard. A user enabled for Spotify can click Connect Spotify, complete PKCE OAuth, browse playlists, inspect tracks, and compare metadata with Jellyfin. Redirect URI, HTTPS reverse proxy, scopes and developer app access restrictions must be configured correctly. Spotify's APIs provide metadata, not downloadable audio files.

**Apple Music:** Apple Music requires a valid developer token and a Music User Token obtained through MusicKit. The user can paste both into the Vaultune account form, which validates them against the Apple Music API and stores encrypted values. A MusicKit token acquisition flow is **not** embedded in Vaultune. Developer-token expiry and renewal are not automated. This connection provides playlist metadata only, not protected audio.

**Credential security:** Tokens and PKCE verifiers are encrypted before insertion into SQLite with ASP.NET Core Data Protection. The key ring is stored under the plugin's data directory (`plugins/Vaultune/keys`). Protect that directory with operating-system permissions and include keys in encrypted backups. Data Protection key files are not guaranteed to be encrypted at rest by the operating system. Do not expose the plugin database, key ring, or reverse proxy logs.

**Optional Jellyfin Web navigation:** Install the community [JavaScript Injector](https://github.com/n00bcodr/Jellyfin-JavaScript-Injector) plugin and add the script from `integrations/jellyfin-web-navigation.js`. It attempts to insert a Vaultune link in the web drawer for enabled users. This is an optional compatibility integration, not a requirement for the plugin backend and not tested against Jellyfin 10.11. Do not modify Jellyfin's core web files manually.

## Build verification gate

The GitHub Actions workflow validates the local SQLite/JavaScript/media checks and then runs `dotnet build --configuration Release --warnaserror`. A compiled artifact is labelled **unverified** because a successful compilation alone does not prove compatibility with a running Jellyfin server. Production deployment additionally requires a matching Jellyfin 12.4 integration environment, authorization tests, real Spotify and Apple Music credentials, and a disposable music library for import tests. Do not install the artifact on a production server before these gates pass.

## Current stable server compatibility

Jellyfin 12.4 uses .NET 10 and is **not binary-compatible with plugins built for 10.11**. This repository now targets `net10.0` and Jellyfin NuGet `12.4.0`, but this change has not been compiled or validated against a live 12.4 server. The target version is not a compatibility guarantee.

**Matching fail-safe:** If multiple Jellyfin items share the same normalized title, artist and album, the matcher reports `ambiguous` instead of silently choosing one. This does not create a playlist or download audio.

### Bulk linking (metadata only)

Connected Spotify and Apple Music accounts can select several playlists and link them as **one-time source records** in one confirmed operation. Each source is validated and created independently; failures are reported without undoing successfully linked sources. This is not the specification's bulk audio transfer: account-based audio import remains unavailable until a licensed audio source and verified integration are implemented.

**Existing-file fail-safe:** An untracked file at an import destination is never silently adopted as a downloaded track. The import reports a failure for that track and leaves the existing file untouched. Quota enforcement checks the configured maximum before downloading.

## Mandatory smoke test before server installation

The build workflow now includes `tests/smoke_jellyfin_12_4.sh`. It builds and starts Jellyfin 12.4 in a disposable Docker container and **fails closed** unless the server startup log confirms Vaultune was loaded. This is a minimum startup gate, not proof that every import, account connector, or permission works. The smoke test has **not been run in this environment** because neither .NET SDK 10 nor Docker is installed. Never deploy the source ZIP as a plugin.

## Install from the Jellyfin plugin catalog (after a verified GitHub release)

1. Publish this repository to `https://github.com/florianthepro/vaultune` on the `main` branch.
2. A maintainer pushes a version tag such as `v0.1.0.0`. GitHub Actions must pass source checks, .NET 10 build and Jellyfin 12.4 Docker startup smoke test before it publishes the release ZIP and updates `manifest.json` on `main`.
3. In Jellyfin, go to **Dashboard → Plugins → Repositories → Add** and enter `https://raw.githubusercontent.com/florianthepro/vaultune/main/manifest.json`.
4. After a successful release, open **Catalog**, install Vaultune and restart Jellyfin.

**Do not install yet:** Until a release workflow has completed successfully and `manifest.json` contains a real release with a valid checksum, this repository intentionally advertises no installable plugin. GitHub Actions needs Contents write permission and permission to push to `main`; branch protection may require adjustments. A successful startup smoke test does not establish that every function in `AGENTS.md` works.

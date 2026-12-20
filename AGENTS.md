# AGENTS.md — Vaultune (Jellyfin Plugin)

Project-specific instructions for LLMs working on Vaultune. Where this file conflicts with a generic AGENTS.md, this file wins.

This is the spec for the finished product: a Jellyfin plugin that imports and syncs music from external services (Spotify, Apple Music, YouTube Music, SoundCloud) into Jellyfin libraries. It should feel like TuneMyMusic, Soundiiz, or Spotify's "Transfer your music" — but native to Jellyfin.

Describe the **what**, not the **how**. Assumed reader: an AI implementing this with effectively unlimited compute.

---

## 1. What Vaultune is

A Jellyfin plugin for importing and syncing music from external services into a user's Jellyfin music library.

**Core promise:** A Jellyfin user connects their Spotify/Apple/YouTube/SoundCloud account, picks what they want, and gets that music in their Jellyfin library — cleanly. The library stays clean. **No update ever happens silently.** Every change to the user's library requires that user's confirmation.

**Why this design:** Jellyfin users share libraries with family, have carefully curated playlists, may have admin-added music. Silent auto-sync is hostile to that. Everything Vaultune does is visible and confirmed.

**Mentality:** This is not a power-user tool with a separate terminal. This is a feature that belongs in Jellyfin's UI, respects Jellyfin's user model, and looks like it was always part of Jellyfin.

---

## 2. How to start (for whoever implements this)

Start by copying the empty Jellyfin plugin template:

```
git clone https://github.com/jellyfin/jellyfin-plugin-template vaultune
cd vaultune
```

Then:
- Rename the project to `Vaultune`
- Change the project GUID (in `.csproj` → `<ProjectGuid>`) — **must be unique**, the template's GUID is used by the template itself
- Update name, description, owner in the manifest (`meta.json`)
- Ensure the plugin targets current Jellyfin stable (10.10 or later)
- Build, deploy to Jellyfin `plugins/Vaultune/`, restart Jellyfin
- Verify the plugin appears under Dashboard → Plugins → Vaultune

The template already demonstrates:
- `IPlugin` entry point
- `IServerApplicationHost` wiring
- `PluginConfiguration` (XML-backed settings)
- `IHasWebPages` (admin config page)
- `IScheduledTask` (background jobs)
- `IHostedService` (long-running workers)
- Build and deploy scripts

**Do not invent your own plugin skeleton.** Jellyfin's plugin system has a specific shape (DI container, hosted services, config classes, per-user data paths). The template shows all of it. Start there, extend from there.

---

## 3. Roles

Two actors, cleanly separated:

**Admin** — runs the Jellyfin server. Decides whether Vaultune is enabled, which services are available, per-user quotas, and whether users can self-configure.

**User** — has a Jellyfin account. Uses Vaultune to bring their external music into Jellyfin.

Admin controls **what is possible**. User controls **what happens within what's possible**.

---

## 4. Admin capabilities

Admin sees Vaultune under **Dashboard → Plugins → Vaultune** (standard Jellyfin admin plugin page) and under **Admin → Users → <user> → Vaultune** (per-user settings).

### Global settings

- **Which services are enabled** (Spotify, Apple Music, YouTube Music, SoundCloud) — per-service checkbox
- **Global quotas** — max imports per user, max tracks per playlist, max total tracks per user
- **Auto-sync default** — whether users may enable source monitoring at all; default: enabled
- **Default removal behavior** — when a track is removed from a linked source: `delete file` / `keep as local-only` / `move to admin store` / `keep in library` (see §9)
- **Admin store path** — where removed tracks go if `move to admin store` is chosen
- **Default library** — which Jellyfin library new imports go into (if server has multiple music libraries)
- **Confirmation requirement** — **not configurable, always on**. See §10. Admin cannot disable it.
- **Background check interval** — how often the scheduler checks linked sources (default: daily at 03:00)
- **Log retention** — how long to keep history entries (default: 90 days)

### Per-user settings

- **Is Vaultune enabled for this user** — on/off (global enable does not auto-enable users)
- **Which services this user can use** — per-service checkbox (subset of global)
- **Quota overrides** — this user gets higher/lower limits than global default
- **Can this user add sources** — on/off; if off, only admin adds sources for them
- **Can this user confirm updates** — on/off; if off, admin must confirm on their behalf
- **Can this user enable auto-sync** — on/off; if off, all linked sources are one-time only

### Admin actions on user's behalf

- **Add source** — admin can link a playlist to a user's library
- **Confirm pending update** — admin can confirm on user's behalf (if allowed)
- **Reject pending update** — admin can reject
- **Reset user's Vaultune state** — clears sources + history (imported music stays)
- **Force re-check** — trigger background check immediately for a user

### Admin visibility

- Full audit log across all users (filterable by user, service, action)
- Active imports count (how many currently running)
- Pending updates count per user (who's waiting for confirmation)
- Storage usage per user (how much imported music they have)

---

## 5. User capabilities

User sees Vaultune under their Jellyfin user menu (or wherever Jellyfin's plugin architecture allows a top-level entry cleanly).

### User sees

- **Accounts** — one card per enabled service. Shows "Connected as <account>" or "Not connected". Click to connect/disconnect.
- **Sources** — linked sources (playlists from connected services). Each shows: service icon, playlist name, track count, mode (one-time / ongoing), last sync time.
- **Pending Updates** — badge showing count. Click to review.
- **History** — past imports with stats.

### User does

- **Connect** an external account (per service)
- **Browse** playlists/albums/libraries on a connected service
- **Pick** a playlist/library to import
- **Preview** what will be imported (tracks, duplicates, failures)
- **Start** an import (one-time)
- **Watch** progress
- **Confirm** or **reject** pending updates for ongoing sources
- **Refresh** a linked source manually (check now, don't wait for scheduler)
- **Disconnect** an account (all sources from that account become unlinked; imported music stays)
- **Remove** a source (imported music stays, pending updates for it are discarded)

### User does NOT see

- Another user's data (imports, sources, history)
- Admin configuration
- Raw tokens or credentials
- Download tool output (unless they want it — see §11)

---

## 6. Core workflows

### 6.1 One-time import

The user has a playlist on Spotify. They want it once in Jellyfin, no ongoing sync.

1. User opens Vaultune → connect Spotify → browse playlists
2. Pick a playlist → **Preview** opens:
   - "42 tracks in playlist"
   - "40 already in your library (matched by metadata)"
   - "2 new tracks will be imported"
   - "0 tracks failed to match"
3. User confirms → import starts
4. Progress bar: "Fetching metadata… downloading 1/2… tagging… scanning library…"
5. Summary: "2 tracks added to library. 40 skipped (already present). 0 failed."
6. Source is saved as `mode: one-time` — it stays in the Sources list as a record of where these tracks came from, but is never checked again.

### 6.2 Ongoing sync (source linking)

The user wants their Spotify playlist to stay in sync with Jellyfin.

1. Same as 6.1, but user toggles **"Keep in sync"** before confirming
2. Initial import runs (same as one-time)
3. Source becomes `mode: ongoing`
4. Background scheduler checks this source at the admin-configured interval
5. When a diff is detected (tracks added/removed on Spotify) → **Pending Update** is created
6. User sees notification badge in Jellyfin menu: "1 pending update"
7. User opens Vaultune → sees the pending update → reviews diff:
   - "3 tracks added to source"
   - "1 track removed from source"
   - Per-track actions: what will happen (import / remove / move to admin store / keep)
8. User clicks **Confirm** → update applied → library reflects the change
9. Or user clicks **Reject** → update discarded, source remains linked (will re-generate on next check)

**Never automatic.** The library is modified only after user confirmation.

### 6.3 Manual refresh

The user doesn't want to wait for the scheduler.

1. User opens a linked source → click **Refresh**
2. Plugin checks source immediately (in background)
3. If changes detected → Pending Update created (same as 6.2 step 6)
4. If no changes → inline message: "No changes since last sync"

### 6.4 Source record without sync

The user imported a playlist once and wants to remember where it came from, but never wants checking.

- Same flow as 6.1, but `mode: one-time` is explicit
- Source stays in Sources list with "one-time" badge
- Never checked again
- User can later upgrade to ongoing if they want

### 6.5 Bulk transfer

The user wants to import their entire Spotify library (all playlists).

1. User opens Vaultune → connect Spotify
2. Click **"Import all playlists"**
3. Plugin lists all playlists with track counts
4. User selects subset (or all)
5. Preview shows aggregate stats
6. Confirm → imports run sequentially or in small parallel batches
7. Progress shows per-playlist progress
8. Summary: "12 playlists imported. 342 tracks added. 18 skipped. 2 failed (see details)."

---

## 7. What "import" actually means

When the user confirms an import (one-time, batch, or pending update), this is what happens per track:

1. **Fetch metadata** from the source service (title, artist, album, duration)
2. **Match** the track to the target Jellyfin library:
   - First try: exact match by metadata (title+artist+album)
   - Second try: fuzzy match (title+artist, normalized)
   - If no match: proceed to download
3. **Download** the audio file (via external tool — see §14)
4. **Tag** the file with Jellyfin-compatible metadata (ID3 for MP3, Vorbis for FLAC/OGG, MP4 atoms for M4A)
5. **Move** the file to the library path (Picard-style: `Artist/Album/Track. Title.ext`)
6. **Trigger** Jellyfin library scan for the library path
7. **Verify** Jellyfin recognized the item (retry up to 4 times, 2s intervals)
8. **Record** in history: track imported, source, timestamp

**If any step fails:**
- Retry up to 2 times
- If still failing → mark track as failed, continue with next
- Report failures in summary with reasons

**If interrupted (Jellyfin restart mid-import):**
- Resume on startup: re-run the pending import, skip tracks already imported (idempotent by source ID)

**If duplicate** (track already in library):
- Skip silently, count as "already present"
- Unless the file is corrupted (size 0, etc.) → treat as failed and re-download

---

## 8. What "update" actually means

For a linked ongoing source, "update" means: the source on the external service changed since last sync.

**Detection** (scheduled or manual):
1. Fetch current playlist track list from service
2. Compare to last known state (stored per source)
3. Compute diff: `{added: [...], removed: [...], changed_metadata: [...]}`
4. If diff is non-empty → create Pending Update with this diff
5. Store Pending Update in SQLite, notify user

**Pending update contents:**
- Source reference
- Timestamp of detection
- Diff: tracks added to source, tracks removed from source
- For each removed track: what action will happen (per admin's removal behavior)
- For each added track: will it be imported? Will it match an existing library item?

**User sees:**
- "3 tracks added to 'My Chill Playlist'"
- "1 track removed: 'Old Song' — will be moved to admin store"
- Confirm button / Reject button / per-item actions

**On confirm:**
1. Apply the diff: download added tracks, remove/move removed tracks
2. Update source's last-known state to the new state
3. Update library (scan if needed)
4. Record in history
5. Pending update is deleted

**On reject:**
1. Pending update is deleted
2. Source's last-known state stays at the previous state (so next check will regenerate the same diff, which user can reject again)
3. **Optional per-user setting**: "Auto-reject pending updates older than N days" (admin-configurable)

---

## 9. Removal behavior (when track removed from source)

Different admin-configured behaviors, applied to **tracks removed from a source** (not to tracks the user deletes manually from their Jellyfin library):

| Behavior | What happens to the track |
|---|---|
| `delete file` | Audio file removed from disk; Jellyfin library scan removes entry |
| `keep as local-only` | File stays; tagged as "local-only" (not in any sync playlists, but still in library) |
| `move to admin store` | File moved to admin-configured store path (default: `<music_root>/_vaultune/`); Jellyfin library scan removes entry |
| `keep in library` | File stays, tag unchanged; treated as "belongs to library now, no longer Vaultune-managed" |

Removal behavior is:
- **Admin-configurable globally** (default for all users)
- **Overridable per user** (admin picks)
- **Not user-configurable** (users don't decide removal behavior — admin does)

**Confirmation still required.** Even removal requires user confirmation via Pending Update.

---

## 10. Confirmation model

**Hard rule:** No change is ever applied to a Jellyfin library without user confirmation.

Even if:
- Auto-sync is enabled
- Scheduler runs daily
- Source has new tracks
- Admin added the source on the user's behalf

**The flow is always:** Detect → Pending Update → User Confirms → Apply.

**Why:**
- Jellyfin users share libraries with family members
- Users have curated playlists
- Silent modifications are the worst UX for a music library
- It's safer to ask once than to undo a mistake

**Admin cannot disable this.** What admin can do:
- Choose whether users can confirm on their own (vs admin confirms on their behalf)
- Choose default pending-update lifetime (auto-reject if not confirmed within N days)

**Grace period (optional, admin-configurable):**
- If a pending update is rejected but the source hasn't changed since → re-checking may regenerate the same update
- Admin can set "do not re-create pending update for X days after rejection"

---

## 11. What user sees when import fails

Users need to know what went wrong, but not drown in technical details.

**Good failure messages:**
- "Spotify rejected the login. Try connecting again."
- "Track 'Song Name' could not be downloaded. Reason: no matching audio on YouTube."
- "Library scan timed out. Import may still complete — check library in 5 minutes."
- "Apple Music token expired. Please reconnect your account."

**Bad failure messages:**
- "Error 500"
- "Downloader exited with code 1"
- "Exception: NullReferenceException at..."
- "yt-dlp failed"

**Where failures appear:**
- Import summary (if during import)
- History tab (persistent record)
- Notification badge if failed import needs retry

**Technical details:**
- Stored in SQLite history for admin/audit
- Visible to admin in the audit log
- Not shown to regular users by default
- Optional: user can see "details" per failed track if they want

---

## 12. Data model

Stored where Jellyfin plugins normally store data:

**Plugin configuration** (`PluginConfiguration`, XML in Jellyfin's plugin config dir):
- Global settings (§4)
- Per-user settings (map by user ID)

**Plugin database** (SQLite, in plugin's data directory):
- `users` — mirror of Jellyfin users with Vaultune enabled
- `services` — enabled service configs (global)
- `accounts` — per-user service connections: `{id, user_id, service, account_name, status, connected_at}`
- `tokens` — encrypted credentials per user/service: `{id, account_id, encrypted_token, expires_at}` — **encrypted at rest**, admin warned if encryption isn't available
- `sources` — linked sources: `{id, user_id, service, external_id, external_url, name, mode (one-time / ongoing), created_at, last_check, last_state_hash}`
- `imports` — import runs: `{id, source_id, user_id, started_at, finished_at, status (running / done / failed / partial), tracks_imported, tracks_skipped, tracks_failed, error_summary}`
- `pending_updates` — pending updates: `{id, source_id, created_at, diff_json, status (pending / confirmed / rejected), expires_at}`
- `history` — audit log: `{id, ts, user_id, action, source_id, count, detail, admin_id_if_admin_acted}`
- `library_matches` — cache of source track → Jellyfin item ID (speeds up future imports)

**Never:**
- Store plaintext credentials in config files
- Store credentials in logs
- Store user data outside the plugin's data directory

---

## 13. UI structure

### Admin pages

Standard Jellyfin plugin admin page (`IHasWebPages`):
- Path: `/web/index.html#/configurationpage?name=Vaultune`
- Uses Jellyfin's standard plugin config styling

Sections (tabs or scroll sections):
1. **General** — plugin name, version, status
2. **Services** — enable/disable per service; shows external tool status per service (yt-dlp: OK/missing, etc.)
3. **Defaults** — quotas, auto-sync default, removal behavior, library default
4. **Users** — table with per-user settings (enable, services, quotas, can-add-sources, can-confirm)
5. **History** — searchable audit log (filterable by user, service, action)

### User pages

User-accessible page:
- Path: `/web/index.html#/vaultune` (or wherever Jellyfin's plugin web injection allows)
- Uses Jellyfin's standard user UI styling (same fonts, colors, spacing as Jellyfin's music pages)

Sections (tabs):
1. **Accounts** — connect/disconnect cards per service
2. **Import** — browse connected services, pick sources, start imports
3. **Sources** — linked sources with mode, last sync, actions (refresh, remove, toggle sync)
4. **Pending** — badge with count; opens pending update list with review/confirm/reject
5. **History** — user's import history

### Notifications

- Badge on Vaultune menu entry when pending updates exist (count)
- Optional toast on next login if pending updates waiting
- Optional email/notification (uses Jellyfin's notification system if available)

### Empty states

Every empty state has a helpful call-to-action:
- "No accounts connected → Connect Spotify"
- "No sources yet → Import a playlist"
- "No pending updates → All caught up"
- "No history → Your imports will appear here"

---

## 14. External tool dependencies

For actual audio download, Vaultune uses external tools — same tools the Python version used:

- `yt-dlp` — for YouTube Music, SoundCloud, Spotify (audio via YouTube)
- `spotdl` — for Spotify metadata
- `gamdl` — for Apple Music download

These tools are **admin-installed on the Jellyfin server** (via apt/pip/etc). The plugin does NOT install them itself. It checks and reports.

**At plugin startup:**
- Check each tool: `which <tool>` or equivalent
- If a tool for an enabled service is missing → service is **disabled** with clear admin message:
  - "YouTube Music requires `yt-dlp` — not found. Install: `apt install yt-dlp` or `pip install yt-dlp`. Then restart Jellyfin."
- If admin tries to enable a service without the tool → blocked with the same message

**During operation:**
- If a tool fails → user gets a clear message (§11); admin gets a log entry
- If a tool disappears mid-operation (uninstalled) → import fails gracefully, source remains linked, next retry will fail the same way until admin reinstalls

**Subprocess calls:**
- Standard pattern: plugin spawns the tool as a subprocess, captures output, parses for success/failure
- Timeout per invocation (default: 10 minutes for download)
- Tool output is parsed minimally — only enough to know if it succeeded
- Full output stored in logs (admin-visible) but not in history

---

## 15. Plugin dependencies

Vaultune may require other Jellyfin plugins. Declared in `meta.json`:

```json
{
  "dependencies": [
    { "guid": "<guid-of-required-plugin>", "name": "Required Plugin Name" }
  ]
}
```

**When Vaultune is enabled:**
- Check all declared dependencies
- If any missing → **refuse to enable**, show admin error:
  - "Vaultune requires `<Plugin Name>`. Install it first from Dashboard → Plugins → Catalog."
- Admin can then install the dependency, then re-enable Vaultune

**Optional dependencies:**
- Some features enhance if another plugin is installed
- Missing optional dependencies → feature is disabled with a note, but plugin works

**Use cases for dependencies:**
- **Shared auth flow** — e.g. `Vaultune.AppleBridge` if Apple Music auth is complex enough to warrant its own plugin
- **Metadata enrichment** — e.g. `MusicBrainz` plugin for better track matching
- **Cloud storage** — e.g. plugin for storing admin store remotely

**Do not:**
- Create circular dependencies
- Make a plugin required unless it truly blocks functionality
- Try to install dependencies from the plugin itself (admin must do it)

---

## 16. Supported services

Each service has a connector that knows:

- **Authentication** — how user proves identity (OAuth / token paste / device flow)
- **Playlist listing** — how to enumerate user's playlists/albums/libraries
- **Track fetching** — how to get track list for a playlist
- **Track downloading** — which external tool to invoke (or direct download if service allows)
- **Track matching** — metadata fields available for matching against Jellyfin

### Initial service support

- **Spotify** — OAuth (preferred) or cookies; metadata via Spotify API; download via `spotdl` (or `yt-dlp` on Spotify-track-to-YouTube matching)
- **Apple Music** — media-user-token flow (paste token from Apple Music web), or device login if gamdl supports; download via `gamdl`
- **YouTube Music** — OAuth (preferred) or URL-based for public playlists; download via `yt-dlp`
- **SoundCloud** — URL-based for public sets; download via `yt-dlp`

### Account connection UX (per service)

The user should never have to know what a "media-user-token" is. Each service's connect flow is:

1. Click **Connect <Service>**
2. Modal opens with:
   - Short explanation
   - If OAuth: "Click here to log in to <Service>" → opens OAuth popup → returns
   - If token paste: "Follow these steps on <Service web>: [short instructions] → paste the token here" + link to instructions
   - Token paste field with placeholder
3. Validate token (test API call)
4. If valid → save encrypted, show **"Connected as <account display name>"**
5. If invalid → error message with hint (see §11)

### Disconnect flow

1. Click **Disconnect** on connected account
2. Confirm dialog: "Sources from this account will be unlinked. Already imported music stays. Sources will be removed. Continue?"
3. On confirm: unlink sources (delete source records from SQLite), delete token
4. Sources list refreshes; imports no longer checkable

---

## 17. Background work

### Scheduled tasks (via `IScheduledTask`)

**Vaultune: Check for updates**
- Runs at admin-configured interval (default: daily at 03:00)
- For each ongoing source: fetch current state, compare to last known state
- If diff → create Pending Update, notify user
- Never apply
- Skips sources whose user has "auto-sync" disabled
- Skips sources whose service is currently unavailable
- Reports per-run: "checked N sources, generated M pending updates"

**Vaultune: Cleanup**
- Runs weekly
- Deletes:
  - Expired tokens
  - History older than retention window
  - Pending updates older than max pending age (auto-rejected)
  - Orphaned library_matches entries (deleted items)

### Hosted service (via `IHostedService`)

For long-running operations (imports):

- One worker per active import
- Import jobs persisted → survive Jellyfin restart
- On startup: resume imports with `status = running` or `status = queued`
- Progress reported via API for polling
- Failure states captured and reported

### Concurrency

- Multiple imports can run in parallel (different sources, different users)
- **Same source**: only one import at a time (lock per source)
- **Same external service**: rate-limited (Spotify API has request limits, YouTube blocks aggressive scraping)
- Rate limit handling: backoff and retry, don't fail the whole import

### Restart safety

- If Jellyfin restarts mid-import:
  - Import is resumed on startup
  - Already-imported tracks are skipped (idempotent by source track ID)
  - Failed tracks from before restart are retried
- If Jellyfin restarts mid-library scan:
  - Library scan is triggered again
  - Plugin waits for scan completion before marking import complete

---

## 18. API endpoints

All under `/Vaultune/...`. Standard Jellyfin auth (user's Jellyfin session or API key).

### User endpoints (auth required, scoped to current user)

- `GET /Vaultune/Accounts` — connected services for current user
- `POST /Vaultune/Accounts/{service}/Connect` — initiate connection (returns auth URL or instructions)
- `POST /Vaultune/Accounts/{service}/Validate` — validate token/callback
- `DELETE /Vaultune/Accounts/{service}` — disconnect
- `GET /Vaultune/Sources` — list user's linked sources
- `POST /Vaultune/Sources` — create source (`{service, external_id, name, mode, url}`)
- `DELETE /Vaultune/Sources/{id}` — remove source
- `POST /Vaultune/Sources/{id}/Preview` — preview what would import
- `POST /Vaultune/Sources/{id}/Import` — start import now
- `POST /Vaultune/Sources/{id}/Refresh` — trigger immediate check for ongoing source
- `GET /Vaultune/PendingUpdates` — list pending updates
- `POST /Vaultune/PendingUpdates/{id}/Confirm` — apply
- `POST /Vaultune/PendingUpdates/{id}/Reject` — discard
- `GET /Vaultune/History` — current user's history
- `GET /Vaultune/Imports/{id}` — import status / progress

### Admin endpoints (admin auth required)

- `GET /Vaultune/Admin/Config` — global config
- `PUT /Vaultune/Admin/Config` — update global config
- `GET /Vaultune/Admin/Users` — all users with Vaultune state
- `PUT /Vaultune/Admin/Users/{id}/Settings` — update per-user settings
- `POST /Vaultune/Admin/Users/{id}/Sources` — admin adds source for user
- `GET /Vaultune/Admin/History` — all history (filterable)
- `POST /Vaultune/Admin/Users/{id}/Reset` — reset user's Vaultune state
- `GET /Vaultune/Admin/Status` — tool status (yt-dlp, spotdl, gamdl presence), service availability

### Response shape

Every endpoint returns one of:

Success:
```json
{ "ok": true, "data": { ... } }
```

Error:
```json
{ "ok": false, "error": "human message", "code": "machine_code" }
```

Errors are always human-readable. `code` is for UI logic (e.g. `TOKEN_EXPIRED`, `SERVICE_UNAVAILABLE`, `QUOTA_EXCEEDED`).

---

## 19. Cleanliness principles

What "clean plugin" means for this project:

**Plugin behaves like part of Jellyfin.**
- Uses Jellyfin's UI conventions (fonts, colors, spacing)
- No external web page
- Uses Jellyfin user accounts, not its own
- Appears where users expect Jellyfin features to appear
- Uses Jellyfin's library manager, not raw filesystem

**No silent operations.**
- No background imports without confirmation
- No silent file deletion
- No silent config changes
- Every library modification is user-visible and user-approved
- Every error is either logged (admin-visible) or shown (user-visible)

**Idempotent by default.**
- Re-importing the same playlist doesn't duplicate tracks
- Removing a source doesn't remove already-imported music
- Confirming a pending update that was already applied → no-op with clear message
- Reconnecting an account doesn't lose source links

**Respects permissions.**
- Non-admin users only see their own data
- Admin can see all users' data (audit)
- Users without Vaultune enabled see nothing of Vaultune
- Admin cannot confirm on user's behalf unless user's setting allows it

**Self-documenting.**
- Every admin setting has a one-line description
- Every error message says what happened and what to do next
- Every empty state has a helpful call-to-action
- Every dangerous action (delete, reset) requires confirmation

**Respects rate limits.**
- Spotify API has rate limits
- YouTube may block aggressive scraping
- The plugin backs off, retries, and reports "rate-limited, will retry in N minutes"
- Never fails a whole import because of one rate limit

**Respects library.**
- Imported music goes into a configurable library path
- Default: `/music/Vaultune/` (or user-configured)
- Uses Picard-style naming: `Artist/Album/Track. Title.ext`
- Metadata written to files matches Jellyfin's expected format
- Jellyfin's library scan is triggered after import
- Failed scans are reported, not silently ignored

**Zero setup to start.**
- Admin enables plugin → works with defaults (all services enabled, sensible quotas)
- User connects an account → sees their playlists → imports
- No config file editing required
- No terminal access required for users

**Logs everything.**
- Every action logged to Jellyfin's standard log
- Sensitive data (tokens, cookies, full URLs with credentials) never logged
- History recorded in SQLite for the History tab

---

## 20. What NOT to do

- **Don't invent your own auth system** — use Jellyfin users and their permissions
- **Don't create a separate web UI** — use Jellyfin's plugin UI framework
- **Don't auto-sync without confirmation** — hard rule, no exceptions, no "power user mode"
- **Don't store credentials in plaintext** — encrypt or mark clearly on disk + warn admin
- **Don't try to install external binaries** — the plugin checks, doesn't install
- **Don't touch Jellyfin's core library files directly** — use `ILibraryManager`
- **Don't schedule your own cron** — use `IScheduledTask`
- **Don't create your own user model** — mirror Jellyfin users
- **Don't log sensitive data** — tokens, cookies, URLs with credentials
- **Don't require manual config file editing** — everything via UI
- **Don't silently apply updates** — always require user confirmation
- **Don't fail silently** — every failure is logged and either shown to user or admin
- **Don't skip library scan** — after every import, trigger scan
- **Don't leave orphaned state** — sources removed → pending updates for them removed

---

## 21. Acceptance criteria

The plugin is "done" when:

### Admin perspective

- Installs via Dashboard → Plugins → Catalog or manual DLL deploy
- Enable/disable toggle works
- Global config: all services can be enabled/disabled
- Per-user config: can enable Vaultune for specific users, restrict services, override quotas
- Can add sources on user's behalf (with the "user must confirm" caveat)
- Can see all users' history and pending updates
- Can force-reset a user's Vaultune data
- Refuses to enable if declared plugin dependencies missing (with clear message)
- Refuses to enable services whose external tools missing (with clear message)
- Logs everything to Jellyfin's standard log
- No plaintext credentials in config or logs

### User perspective

- Sees Vaultune in menu
- Can connect Spotify via OAuth (works end-to-end)
- Can connect Apple Music via token flow (works end-to-end)
- Can browse their Spotify playlists (or Apple Music playlists)
- Can import a playlist → sees preview → sees progress → sees summary
- Music appears in Jellyfin library after import
- Can link a source for ongoing sync
- Update notifications appear as pending updates
- Can review and confirm pending updates
- Can reject pending updates
- Can disconnect accounts
- Can delete a source without deleting imported music
- Sees history of past imports

### System perspective

- Scheduled check runs at configured time
- Never auto-applies updates
- Doesn't duplicate tracks on re-import
- Doesn't fail hard on rate limits (backs off, retries)
- Doesn't leak credentials in logs
- Doesn't expose other users' data to a user
- Survives Jellyfin restart mid-import (resumes)
- Refuses to enable when dependencies missing

---

## 22. The "finished import service" test

A user opens Jellyfin on Monday morning. They want to bring in their Spotify playlist.

**What they should be able to do:**

1. Click their profile menu → **Vaultune** (top-level entry, not buried)
2. See "Connect Spotify" card
3. Click → Spotify OAuth in popup → login → returns
4. See "Connected as <name>"
5. Browse their Spotify playlists (with track counts shown)
6. Click a playlist → **Preview**: "42 tracks, 40 already in library, 2 new"
7. Click **Import** → watch progress
8. **Summary**: "2 new tracks added to your library" + link to library
9. **Done**

Optionally:

10. Toggle **Keep in sync** on this playlist
11. Walk away
12. Later that week: notification "Pending Update: 3 new tracks, 1 removed"
13. Open Vaultune → review diff → **Confirm**
14. Library updated

**Or:**
12. Open Vaultune → click **Refresh** on the playlist
13. No changes → "All up to date"
14. Or "3 new tracks, 1 removed → [Review] [Reject]"

That's what a finished service feels like. That's the bar.

---

**If this file is unclear, ask before implementing.** If something is missing from this file but clearly needed for a clean, safe, Jellyfin-native import service, propose adding it here first, then implement. The goal is not "make it work" — the goal is "make it feel like it was always part of Jellyfin, and never make the user regret enabling it."

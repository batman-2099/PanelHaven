# Panel Haven reference

[Back to the README](../README.md) for installation, development commands, help and licensing.

Commands and source paths in this guide are relative to the repository root unless stated otherwise. Verification records describe past runs, not current CI status.

## Docker installation

Use Docker Engine on a Linux host with the Docker Compose plugin. Clone the repository first and run commands from its root. This builds a local image; no published registry image is required. The host needs no .NET SDK. Rootless Docker has different host-network and UID-mapping behavior; the installation below assumes a standard Docker Engine daemon.

### Paths and permissions

Choose an existing comicbook directory and a separate private state directory outside the checkout and library. Run the container as the non-root host user who owns the state directory and can read the comicbooks. For source write-back, conversion, organization and deletion, that user also needs appropriate file and directory write permissions. Do not recursively change ownership of an existing library or strip its ACLs to make it work.

Create the state directory as that user:

```bash
install -d -m 700 "$HOME/.local/share/panelhaven-docker"
id -u
id -g
```

Create a `.env` file in the repository root with your actual numeric UID/GID and absolute paths. The values below are examples; replace them. If `.env` already exists, edit it rather than overwriting it.

```dotenv
PANELHAVEN_UID=1000
PANELHAVEN_GID=1000
PANELHAVEN_STATE_DIR=/home/your-user/.local/share/panelhaven-docker
PANELHAVEN_LIBRARY_DIR=/absolute/path/to/comics
```

Keep `.env` private (`chmod 600 .env`); Git and the Docker build context exclude it. Do not set the UID to `0`. Both bind sources must already exist; Compose refuses to silently create a mistyped path. On SELinux-enforcing hosts, arrange an appropriate container-access label for the selected directories without relabeling unrelated data.

The state bind contains `data/panelhaven.sqlite`, `data/keys/`, thumbnails, sibling lock files, and `settings.json` plus its recovery copy. The settings file stays outside the movable data directory. Recreating the container does not remove these files. Back up state and settings; comicbook files need their own backups.

The library bind is writable so explicit administrator file operations can work. For a read-only collection, add `read_only: true` to the `/library` volume in `compose.yaml`; source-changing operations will then be refused, while catalog edits and private reading data still use the state mount. Add other libraries, Archived or Unsorted as separate non-overlapping binds and configure their **container paths** in Server settings. Mounts expose only the directories you choose.

### First start

```bash
export PANELHAVEN_ADMIN_USERNAME=admin
read -rsp 'Initial administrator password (12–256 characters): ' PANELHAVEN_ADMIN_PASSWORD; echo
export PANELHAVEN_ADMIN_PASSWORD
docker compose config --quiet
docker compose up -d --build
docker compose logs --tail=100 panelhaven
```

Open <http://127.0.0.1:5178> on the Docker host and sign in. The configured `/library` scans automatically. After confirming that your account works, remove the bootstrap credentials from both the shell and the container:

```bash
unset PANELHAVEN_ADMIN_USERNAME PANELHAVEN_ADMIN_PASSWORD
docker compose up -d --force-recreate
```

The existing account remains in SQLite; empty bootstrap variables do not reset it. Credentials are passed only at runtime, never as build arguments. Users with access to the Docker daemon can inspect container environments and mounted data, so treat Docker access as privileged.

### Networking and host controls

The service uses host networking and listens on `127.0.0.1:5178`. There is no Compose `ports` mapping: bridged connections do not retain a loopback peer and the application's local-only security check would reject them. Port 5178 must be free. Host networking shares the host network namespace; it does not expose the listener beyond loopback by itself.

For remote use, configure a certificate-backed HTTPS listener or a TLS-terminating proxy on the same host using [HTTPS and trusted proxies](#https-and-trusted-proxies). Mount certificates read-only if needed, allow the exact hostname, and trust only the proxy's actual IP. Do not disable HTTPS enforcement or broaden proxy trust to work around a 403. A proxy in another container cannot reach this service through its own loopback unless it also shares the host network.

Saved Server settings override the initial environment. Keep data, settings and any relocation destination inside persistent mounts; moving state into the container's writable layer loses it when the container is replaced. Keep libraries separate from state. Existing non-container installations require a backup and a reviewed path migration; do not mount their state blindly under different library paths or run both instances against it.

Use Docker for lifecycle management. In-app systemd startup/restart controls and the systemd scheduled-backup timer are unavailable inside this image; it deliberately contains no systemd, Docker socket or privileged host integration. Ordinary server settings and the backup CLI remain available. Arrange scheduled backups with the host scheduler if required.

### Restart, update and backup

```bash
docker compose restart panelhaven
docker compose logs --tail=100 panelhaven
```

Before updating, create a new live snapshot using the running container. The destination must not already exist:

```bash
docker compose exec panelhaven mkdir -p /var/lib/panelhaven/backups
docker compose exec panelhaven dotnet PanelHaven.Web.dll --backup-live /var/lib/panelhaven/backups/before-update
```

This backs up the database and signing keys, not comicbooks or `settings.json`. Preserve the settings and its `.previous` recovery file separately, keep protected off-host copies, and follow the [restore instructions](#backup-restore-and-root-relocation) before replacing active state. Never copy only the live SQLite main file.

After updating the checkout to the desired revision:

```bash
docker compose build --pull
docker compose up -d
```

To stop and remove the container, run `docker compose down`. Bind-mounted data stays on disk.

The image runs the published Release application using the ASP.NET runtime, not the SDK. `.dockerignore` restricts build inputs to application source, browser assets and the existing backup helper; local state, credentials, build outputs and the optional reference checkout are excluded. Native thumbnail/archive libraries come from the application's existing packages.

Image distribution remains subject to the [unresolved project licensing and provenance](../README.md#license-and-attribution). These instructions do not grant redistribution rights.

### Docker verification

Verified on Linux x64 with a disposable Docker daemon: Release image build, Compose startup as UID/GID 1000 with dropped capabilities, loopback-only listening, anonymous catalog denial, authenticated scanning, native JPEG thumbnail generation, PNG page delivery and live backup. Recreating the container after removing bootstrap credentials retained the existing session, book ID, completed reading progress and saved server settings. State/settings permissions were checked, and the exported build context contained only the 42 intended source/asset files. The test daemon used an isolated rootless network with explicit test forwarding; a standard rootful daemon, other architectures, remote TLS and container-specific source-changing workflows were not independently exercised.

## Configuration

See [initial configuration](../README.md#configuration) before using server administration.

### Web-based server administration

**Server settings** is an administrator-only page at `/#settings`, opened through the header's hamburger menu (left of **Sign out**) under **Administration → Server settings**. The same menu contains **Change password** for signed-in users and the administration actions for administrators. Section buttons jump to configuration groups or Save without changing the route. It supports bookmarks, reload and browser Back/Forward; **Back to library** returns to the catalog. Leaving with unsaved settings or credentials requires confirmation, and navigation is blocked while a settings request is running. Every save, startup change, restart or data-relocation request requires the current administrator password and request-protection header; stale revisions are rejected rather than overwriting another administrator's changes.

On desktop, the section navigation stays in view while scrolling. Form fields use paired columns where space permits, including separate Metron and Comic Vine credential groups; phones use a single column with wrapping section navigation above it. Restart and draft status sit beside Reload, while **Review and save** groups the administrator password, save action and result. Service actions and data relocation remain separate from configuration saving.

To check page navigation, sign in as an administrator on an idle library page and run `web-checks/settings-page-check.js` in the browser console. It checks routing, skip navigation, focus return, draft-discard confirmation, secret-input cleanup and browser Back without saving settings.

The screen edits library roots, independent metadata-provider credentials, listening addresses/ports, HTTPS enforcement, allowed hosts, trusted proxies, certificate/private-key paths and certificate password, plus backup destination, daily time and retention. Secrets are write-only: blank keeps the existing value, a replacement sets it, and **Clear** removes it. Existing secrets are never returned to the browser. Certificate files must already exist on the server; HTTPS listener configuration is validated before saving.

Settings are atomically persisted with private permissions. By default the file is the **initial** `DataPath` followed by `.settings.json`, outside the movable data directory. For a stable explicit location, launch with `--ServerSettingsPath /private/config/server-settings.json`; its parent must exist. This bootstrap locator remains host-managed so the server can find its configuration. Saved managed settings override their original environment/CLI values, including cleared secrets and shortened lists. Offline backup, restore and library-root relocation commands retain their explicit CLI paths and bypass server-settings overrides.

Each serialized settings and recovery document is limited to 128 KiB of UTF-8, including JSON escaping. An oversized save is rejected before either file or the settings revision changes; shorten values or use fewer library roots.

Application/library/network/secret changes require restart. The screen distinguishes saved settings from the running configuration. Backup scheduling is applied when saved and checked against actual user-service status; a saved schedule is not proof of a running timer. A private `.previous` file retains the known running configuration for manual recovery. Both files can contain secrets: keep them outside web roots, protect their storage, and back them up separately. If a network change locks you out, stop the service, restore that recovery file over the settings file and restart. Saved network bindings may need a reachable hostname instead of `*` or `0.0.0.0` when reconnecting.

Git ignores the default `web/data.settings.json`, its `.previous` recovery copy, and their temporary-write files. Custom settings paths may not be ignored: keep secret-bearing configuration outside the checkout, and never stage it with source files.

On Linux with user systemd, startup controls install/update this installation's owned `panelhaven.service`, then enable or disable it. **Restart server** performs a controlled handoff/restart; it never runs an administrator-supplied shell command. The managed service refuses to start if its settings file is missing. Foreign units, another installation's units and custom drop-ins are not overwritten. Startup without login depends on user-manager lingering, which the app does not grant. Unsupported hosts can edit application settings but show host controls as unavailable. Firewall rules, DNS and certificate issuance remain operating-system/external-service responsibilities.

**Relocate application data** is a separate confirmed workflow, not an ordinary path edit. Choose a new, nonexistent destination whose parent exists, separate from library roots, backups, application files and settings. The next startup acquires exclusive leases, copies and verifies the database, signing keys and other state, then commits the new path only after durable publication. Allow downtime and disk space for the full copy. A failed move retains the original active location and reports the failure; lease contention leaves the request queued. After a successful move, `.previous` uses the new data directory with the last working server settings. The source is never deleted. After successful cutover that retained copy becomes stale as new reading activity occurs—do not switch back casually or run both copies.

## Working behavior

- Password-hashed accounts, database-validated cookie sessions, login/password-change rate limiting, administrator/reader roles, account creation/removal, password changes and administrator resets.
- All authenticated users can read the same configured library after completing any required password change. Only administrators can manually scan, edit shared metadata, inspect maintenance reports, permanently delete selected comicbooks, remove confirmed missing catalog entries or manage accounts. Reading position, completion, bookmarks, ratings, lists, list folders and reader preferences are per-user.
- Paginated browsing (24/48/96 comicbooks or stacks per page), independent series/publisher/folder sections and stacks with exact drilldown, arrangement by series/title/natural issue number/publisher/page count/personal rating/list order, ascending/descending order, publisher/availability/exact-rating filtering, and per-user unread/in-progress/completed filters. Series stacks show the book count and private completed-book percentage for the current filters. Search covers title/series/number/publisher/summary. Opening page zero counts as started; unread means no saved progress row.
- Recursive background scans of CBZ/ZIP, CBR/RAR4/RAR5, CB7/7z and CBT/TAR, including supported solid archives, with progressive counters, cancellation and reconnection after browser reload. Scans run at startup, after debounced filesystem changes and on manual request. Only one scan runs at a time. Already-hashed unchanged archives are skipped using file size and modification time, without opening them. Successful imports are committed individually; cancelling retains them.
- Embedded `ComicInfo.xml` import, preserving unknown fields, attributes and nested page metadata. Embedded `ComicBook.xml` is retained separately. ComicInfo wins when both exist; ComicBook fields are used if ComicInfo is absent. Legacy read position is not assigned to any new user.
- Database-only editing of 42 scalar metadata fields, including creators, dates, ratings, tags and custom values; sparse atomic bulk edits of up to 100 books. Rescans preserve edited metadata. These catalog edits never modify source comicbooks.
- Private manual reading lists with add/remove/reorder controls, nested list folders, and smart lists whose rules use current metadata, the owner's reading progress and personal ratings. List membership combines with normal search, sorting, filters and pagination.
- Native lazy-loading generated JPEG thumbnails and a responsive reader with single-page, continuous-scroll and two-page-spread modes; fit-page/fit-width, 50–300% zoom with native scroll/pan, fullscreen, RTL navigation, touch swipes and saved per-user preferences/progress.
- PNG, JPEG, GIF and WebP pages. Unsupported page formats are not counted/displayed. Thumbnails use the first page/frame, respect EXIF orientation, preserve aspect ratio and fit within 320×480 without upscaling. Transparent backgrounds become white.
- Thumbnails are cached under `DataPath/thumbnails`, one atomically replaced file per book. Cache revisions include the cataloged content hash, so rescanning a changed archive invalidates its cover even if size and modification time are unchanged. Cache hits validate source location/revision but do not reopen or decode archives, and do not wait for other thumbnails to generate. Malformed headers and missing or truncated JPEG payloads regenerate on demand; removed/unsafe sources cannot serve cached covers.
- Static assets revalidate with the server to avoid mixing old scripts with updated HTML after deployment. Hard-refresh once when upgrading a browser that cached assets from an older release.
- The shared dark palette reserves blue for primary actions and selected states, green for metadata saves and reading progress, yellow for missing-issue and intake cues, and red for destructive actions/errors. Routine actions use neutral navy surfaces. Labels, disabled states and focus rings remain independent of color; solid surfaces and restrained shadows provide depth without added animation.

The shared app design is documented in `design.md`. The library uses a navigation rail beside the catalog on desktop, compact navigation on smaller screens, and two cover columns on phones. Server settings places section navigation beside its form when space permits. The reader retains its full-window canvas. No external fonts or frontend dependencies are required.

### Browse controls and navigation

Use **Collection** to switch between Library, Archived and Unsorted, **Reading** for reading and discovery views, and **Reading lists** for manual and smart lists. On narrow screens, open **Browse library** for these destinations. Grouping, stacking, sorting and direction appear above search on desktop and inside **Filters & display** on smaller screens.

Open the **Account** menu for account and administration actions. Escape closes it and returns focus to its trigger. Administrators can inspect scan status and results there from the library or settings. Cancel and check-status actions keep the menu open. Dismissing a finished scan restores focus to the menu trigger; dismissal is remembered per account in this browser until a new manual scan, changed counts or new errors. If browser storage is blocked, dismissal lasts only until reload.

### Advanced filters

**Advanced filters:** open **Filters & display → Advanced filters…** to combine rules using the existing smart-list editor. **Apply filters** filters the current catalog without creating a list. Rules combine with search, reading status, publisher, rating, availability and the selected reading list before grouping, stacking, counts and pagination. The disclosure shows an active-filter count. **Clear filters** clears those filters while retaining Location, Group by, Stack by, arrangement and display choices (List order returns to Number when no list is selected). Browser Back/Forward, reload, stack navigation and reader/settings return retain applied rules.

- **Issue ranges:** combine Number ≥ 20 and Number ≤ 40 using All. Ordering is natural, so 2 precedes 10 and 02 compares equal to 2; specials retain their natural textual placement. Use Format for annuals and Number → Not set for unnumbered comicbooks.
- **Dates:** Publication date and Date added accept calendar-date comparisons. Year, Month and Day support partial publication metadata; an exact publication date requires a valid complete date. Days since added supports rolling recent-import windows. Added dates use UTC; unknown legacy timestamps remain Not set.
- **Reading:** Days since last read measures time since your saved progress was updated, including completion updates. Unknown activity remains Not set. Series reading status classifies an exact named series as unread, completed, or in progress across its whole Library/Archived/Unsorted area, not just the filtered subset; another account's progress is never included. Unnamed series have no series status.
- **Collection gaps:** Has missing issues finds inferred gaps between known whole-number issues within the same named series, volume and location, using the same rules as the maintenance report. Cataloged unavailable issues still count as owned. This does not prove publication or infer issues outside known bounds.
- **Metadata:** filter creators (including writer, artist, inker, colorist, cover artist and translator), characters, teams, genre, tags, volume and other supported metadata fields. Not set/Is set finds unknown/known values. Existing catalog-field semantics are retained, including filename-derived display titles.
- **Files and lists:** filter file type using extensions without a dot (`cbz`, `cbr`, etc.), page count and file size in MiB (1,048,576 bytes). Manual list membership supports a particular owned list, exclusion from it, or no/any manual list; nested All/Any rules combine memberships without recursively evaluating smart lists.

**Save as smart list…** saves only the advanced rules, with a name and optional folder; current basic filters, location and display choices are not saved or changed. Preview uses the regular Library and advanced rules only, without current basic filters. Applying uses the current area and basic filters. Selecting a fixed series discovery view clears advanced rules along with its other unsupported filters.

The existing `/api/books` and `/api/book-groups` routes accept optional `filter` JSON shaped as `{"match":"all","rules":[{"field":"Number","operator":"greaterOrEqual","value":"20"}]}`. It uses the same validated rules as saved smart lists, with a 6,000-character percent-encoded filter limit; the browser also checks the complete browse URL length. Oversized requests require shorter values or fewer rules, not silent truncation.

### Recently added and cover selection

Each account receives a **Recently added** smart reading list once, containing comics first added to the catalog within the last 30 days. It updates automatically and can be renamed, edited (using the **Days since added** rule), moved into a folder, or deleted without being recreated. Existing same-name lists are preserved. Addition time is recorded only when a comic is first imported; rescans, metadata edits, and moves do not reset it. Books cataloged before this tracking was introduced have an unknown addition date and are excluded rather than being falsely marked new.

Book cards omit file paths and the routine “available” label. Missing/unavailable warnings remain visible; full locations remain in book details. Catalog series stacks show the book count and completion percentage centered inside the progress bar, without the unread/in-progress/completed count breakdown. Progress bars align along the bottom of each grid row even when series titles wrap.

Series stack covers show your first available issue not marked completed, including an issue in progress, in natural issue-number order (2 before 10). If every available issue is completed, the cover falls back to the first available issue; if none are available, the existing unavailable-cover placeholder remains. Selection respects the current filters, location and section, regardless of arrangement direction. Series discovery views use the same selection rule.

### Catalog views

**Catalog views:** choose **Unread**, **In progress**, **Completed**, **Next issue**, **Recently updated**, or **Newly added** under **Reading**. Choose **Library** to browse all books again. Series discovery also offers **Return to previous browse view** to restore the search, filters, arrangement, list, page and stack context from before discovery. These series views are inspired by [Kavita's series feeds](https://github.com/Kareadita/Kavita/blob/develop/Kavita.Database/Repositories/SeriesRepository.cs) and use the main catalog grid and pagination.

The **Reading lists** section in the desktop sidebar and mobile **Browse library** menu opens manual and smart lists directly. Filed lists appear under their folder paths. Selecting a list there opens its individual Library issues; manual lists use their saved order. From the library, expand **Manage lists** in the sidebar to create a list, edit or delete the selected list, or manage folders.

To filter within **Archived** or **Unsorted**, open that collection first. Under **Filters & display**, choose **Reading list**, **Reading status**, or both. Unlike the sidebar shortcuts, these filters retain the collection.

- **In Progress:** your started, unfinished comicbooks in the selected location, without an inactivity cutoff. Selecting it sets **Stack by → None**; the normal grouping, search, list, arrangement, and book filters remain available. Covers resume the saved reading position; missing/unavailable comicbooks open their details instead. Completed comicbooks disappear on refresh or return from reading. This view uses the existing authenticated `/api/books?status=in-progress` query and needs no smart list. Removing the old In Progress smart list does not remove comicbooks or reading progress; other custom lists are untouched.
- **Next Issue:** your started but not fully completed series, ordered alphabetically by publisher, then series, ignoring case and before pagination. Existing series stacks remain intact; a series with multiple publishers sorts under its alphabetically first publisher. A series qualifies when you saved progress within 30 days or it received a comicbook within 7 days. Opening page zero counts as started, consistent with Panel Haven's existing progress model. Finishing every cataloged issue removes it; adding an unread issue can bring it back. Opening a stack from **Next issue** takes you to the first readable in-progress issue, or the first readable unread issue if none are in progress. Progress is private to your account. Legacy progress with no recorded activity date stays eligible until real progress establishes a date; migration never invents historical activity.
- **Recently Updated Series:** series that received at least one comicbook in the last 12 days, newest addition first. Metadata edits, unchanged rescans, and moves do not count as new additions.
- **Newly Added Series:** series ordered by the earliest addition date among their current cataloged comicbooks, newest first. If any comicbook in a series has an unknown legacy addition date, that series sorts after known-date series rather than being falsely promoted by a new issue.

The three series views include named series from regular Library locations only, using the same exact series keys and per-user completion counts as normal stacks. Selecting one suspends the previous browsing context, clears active search, reading-list, publisher, rating, and availability filters and fixes **Group by → None / Stack by → Series**. Unsupported book filters are hidden; root-level arrangement controls are hidden because each series view has its own ranking. Opening a series initially shows its comicbooks in ascending issue order and enables Sort by and Direction within that stack. **Return to previous browse view** restores the suspended context, including across reloads. Choosing a book reading status instead restores ordinary filtering without that restoration; choosing a reading list exits the series view. Series choices are disabled in Unsorted and Archived, and switching there resets a selected series view to All books. Reading activity and refreshes update the selected view without automatically opening a book. `GET /api/series-shelf?kind=on-deck|recently-updated|newly-added&page=1&pageSize=24` requires authentication, accepts page sizes 1–100, and returns the existing group-page contract. The dependency-free C# checks cover privacy, date windows, migration, relocation, and ordering. `web-checks/series-shelves-check.js` covers the dropdown series views on an explicitly disposable server; 25+ recently added, started series exercise pagination at 24 items per page. `web-checks/in-progress-shelf-check.js` checks real saved-position resume and completed-book removal from the In Progress view.

Only the selected catalog view is loaded; there are no background shelf requests. Returning from the reader or settings restores the originating comicbook or group when it remains available; otherwise focus falls back to the page indicator. Catalog totals and “Showing…” counts are omitted; pagination, loading, empty-state and error messages remain. Manual-list reordering preserves focus on the moved comicbook's ordering control. Removing draft rules or custom metadata rows returns focus to an available Add control.

Opening a stack creates a browser-history entry. **Browser Back** restores the originating catalog view, Location, search, reading list, Group by, Stack by, Sort by, filters, page, collapsed sections, and card focus; **Forward** reopens the exact stack with its saved view settings. This also supports stepping back from the reader to its stack and then to the originating catalog view. Reloading retains the current account's catalog state, including the return view after reloading the reader or settings. History navigation continues to respect reader-save and unsaved-settings guards. Pre-update catalog snapshots without the independent controls are discarded rather than interpreted as the new layout.

### Grouping and sorting

**ComicRack-style browse controls** are independent:

- **Group by:** None, Series, Publisher, or Folder. Creates labeled sections with native collapse/expand controls. Sections are ordered alphabetically, with exact keys kept distinct. Collapse state survives refresh, arrangement changes, and browser history.
- **Stack by:** None, Series, Publisher, or Folder. Series stacks keep each volume of a series separate within its section. Issues without a valid volume share their own stack for that series. If different runs have the same name in a section on the current page, a secondary label shows the volume or “Volume unknown”. Opening a stack shows only its members; None shows individual comicbooks.
- **Sort by:** orders the comicbooks or stacks within each section. Direction applies to this order, not to the section headings. Issue numbers use natural ordering, so 2 precedes 10. A stack uses the lowest matching member value for ascending arrangement, or the highest for descending arrangement; ties use stable stack labels and keys. List order follows the selected manual list.

The default is **Group by → Publisher / Stack by → Series / Sort by → Number**, ascending: publisher sections containing series stacks. Saved catalog views retain their selected controls. Inside a stack, **Back to stacks** restores its originating controls, page, collapse state, and focus.

Individual comicbook tiles show series and issue number once, plus reading status. The full title remains in Book details and the reader; missing series and issue metadata displays “Unknown series.”

Filtering, section ordering, and stack aggregation happen before pagination. Pages count comicbooks or stacks, not section headers, and a large section can continue on the next page. Existing `/api/books` and `/api/book-groups` query parameters retain their meanings: `groupBy`/`groupKey` address stacks, while optional `sectionBy`/`sectionKey` address sections. Responses include page-local `sections` ranges (`key`, `label`, `start`, `count`) alongside their existing items. `/api/book-groups` accepts optional `sort` and `direction`; omitting `sort` retains its original alphabetical stack ordering.

Inside a named series, dashed **Missing issue** placeholders mark gaps between known non-negative whole-number issues within each volume in the selected location. For example, issues 30–39 without 37 show a #37 placeholder between #36 and #38 when sorted by Number. Gaps use the entire series/volume in that location, not just the current page or filtered results, so search, reading status, and list filters do not falsely mark owned issues missing. Numeric Volume metadata identifies the run; missing, invalid or negative volumes form a separate unknown-volume group rather than borrowing the publication year. Cards label their volume. Existing unavailable/missing-file catalog entries still count as known issues. Decimals and specials do not establish whole-number bounds, and nothing is inferred before the first or after the last known issue. Gaps follow their neighboring book from the same volume across pagination (the lower neighbor for descending Number order); other sorts retain that association. More than 100 consecutive missing numbers use one labeled range card. These are inferred numbering gaps, not confirmation of publication, and never create files, catalog entries, selections, or reading progress; book counts remain unchanged.

### Selection and reading status

Select comics using the checkbox at the bottom-right of each cover. Its compact 28px background retains a 44px touch target. While any comic is selected, clicking a cover toggles its selection and the sticky selection bar keeps the count and **Clear** visible. Open **Actions** for **Select page** and other bulk operations. Once the page is selected or the 100-book limit is reached, that button becomes **Unselect all**; clicking it clears selections across all pages. Otherwise, clicking a readable comic opens the reader directly at the saved reading position; book details remain accessible from the reader. Missing/unavailable comics and books without readable pages still open details. Clearing the selection restores direct reading and hides the selection toolbar. Run `web-checks/selection-check.js` in the browser console on an idle library containing at least two readable books to check selection and reader navigation; opening the reader may update reading progress.

Selection mode also offers **Read** and **Unread** for up to 100 selected comicbooks across pages. Read sets completion to 100% at the final physical page; Unread clears personal progress to 0% and returns the comicbook to the Unread filter, not In progress. These actions affect only the signed-in account and refresh cards, filters, and group percentages without clearing the selection. `POST /api/reading-status` accepts `{bookIds, completed}` and validates the whole selection before an atomic update; comicbook files, metadata, bookmarks, ratings, list memberships, and other accounts remain unchanged.

### Import completed reads from Kavita

**Import completed reads from Kavita:** sign in as an administrator, open the hamburger menu → **Import Kavita read status…**, choose a Kavita backup ZIP, and click **Preview read status**. Select the source Kavita user and preview again if the backup has multiple users; a single user is selected automatically. Review the ready, already-read, unmatched and ambiguous results, then click **Mark matched books read**. Results are filterable and paged in groups of 50.

Only fully completed Kavita chapters are imported; partial chapters are skipped. Every file in a completed multi-file chapter is considered. Matching uses case-insensitive filename stems across all configured locations, allowing supported comicbook extensions to differ after conversion. Duplicate filenames are narrowed by their final publisher/series/filename path components. Anything still ambiguous or unmatched is skipped—there is no fuzzy metadata matching.

The import marks matched comicbooks completed at their final physical page for **the signed-in Panel Haven account only**. Already-completed books retain their existing page and timestamp. It never marks books unread or changes other accounts, source files, metadata, ratings, bookmarks, or lists. Duplicate source matches update each target book once. Changed previews are refused atomically; preview again after a conflict or uncertain response rather than retrying an old apply.

Accepted backups contain exactly one root `kavita.db`, without SQLite sidecars. Limits: 256 MiB ZIP upload, 512 MiB expanded database, 10,000 ZIP entries, and 100,000 completed source files per selected user. SQLite schema, integrity and bounded queries are checked read-only; malformed, unsupported, ZIP64 and multipart backups are refused. Other archive contents are ignored and temporary upload/database copies are removed after each request. Backups can contain credentials and personal data: use HTTPS remotely, keep them private, and do not commit them. Root-level `kavita_backup_*.zip` files are ignored by Git.

Administrator API: `POST /api/reading-import/kavita/preview[?sourceUserId=ID]` and `POST /api/reading-import/kavita/apply?sourceUserId=ID&revision=REVISION`, each with the raw ZIP body, `Content-Type: application/zip`, and `X-PanelHaven-Request: 1`. The apply revision comes from preview; no target-account parameter is accepted. Upload limits are raised only for these two routes.

Selection controls keep **Read** and **Unread** together under **Mark selected**. Metadata, exports, organization, and list-membership actions are under **Actions**. The **Choose a list** dropdown retains its accessible label without a visible heading. Clearing selection announces the result.

### Permanent deletion

**Delete selected permanently:** administrators can select up to 100 comicbooks across pages, then click **Actions → Delete selected permanently…**. After safety checks, a review dialog lists the selected count, titles, and source paths. Cancel receives initial focus; Cancel or Escape preserves the selection and deletes nothing. Only **Delete permanently** submits the checked selection. This permanently removes the selected source files and catalog records for all users, including their progress, ratings, bookmarks, list memberships and per-book history. There is no trash or undo.

Permanent deletion currently requires Linux. Preparation checks the complete selection before any deletion; its revision binds file bytes, identity, security, parent directories and catalog state. Unsafe paths, symlinks, hardlinks, read-only/inaccessible sources, changed previews and pending file operations are refused. Source ACLs and other attributes are fingerprinted, not stripped. Stop external file writers during deletion: filesystem checks cannot atomically coordinate arbitrary other programs.
Selected comicbooks whose sources are confirmed missing, including missing parent folders, are removed from the catalog without deleting a file. A restored source or inaccessible library invalidates the preview.

During safety checks, review and deletion, selection changes and navigation are guarded and requests are not automatically retried. After the review closes, progress and per-book errors appear inline in the library. Fully successful deletion clears the status message and returns focus to the page indicator without a persistent success summary. Successful IDs are deselected; failures remain selected with per-book explanations and completed/failed counts. Partial completion cannot be rolled back. A file can be deleted before catalog cleanup fails or the server stops: rescan, then use **Library maintenance → Remove catalog entry** for its confirmed missing record. If the response is lost, refresh and inspect files/catalog before another action. `POST /api/books/delete-preview` accepts `{bookIds}`; `POST /api/books/delete` additionally requires `{expectedRevision, confirmed:true}`, supplied after explicit review confirmation. Both are administrator-only and require the existing mutation-protection header. `web-checks/deletion-check.js` exercises real reviewed deletion on explicitly disposable fixtures, cancellation preservation, busy guards, inline status/focus, lost-response handling and reader denial.

Sign out and Change password cannot navigate away while deletion is pending. Forced session expiry still clears authenticated state.

### Layout, focus and navigation behavior

Folder management, comicbook export and deletion review use compact dialogs up to 40rem wide. Dense editors and comparisons retain the 1200px desktop layout; all dialogs are constrained to the viewport. Primary actions and form submissions use solid blue buttons; secondary actions use neutral navy surfaces without raised shadows, while quiet controls remain outlined. Delete/remove buttons and selected metadata Remove / reset actions use red. Supporting labels, hints, status text and reading percentages use a 14px minimum at the default root size; body and input text retain their existing sizing. Keyboard focus retains a high-contrast light-blue ring. The book-details rating dropdown retains a screen-reader label without a visible heading.

**Manage lists** exposes list creation and management. Each individual comicbook has **Details**, opening inspection and management without entering the reader, including during selection mode. Selection instructions explain that covers select or deselect until selection is cleared. New scan errors expand results inside the Account menu without opening it, while unchanged polling respects manual collapse. Background folder watching remains enabled without a separate watcher-status display.

Inside a stack, **Back to stacks** and the series title sit on the left of the top pagination row. **Previous**, the page indicator, and **Next** remain centered across the catalog independently of the title width. On narrow screens, stack navigation sits above the centered paging controls.

Pagination focuses the page indicator, or the visible status message for empty results and errors. Results cannot be activated while replacement results load. Administration dialogs return focus to the account-menu trigger; Move / reorganize opens at its heading; metadata filters move focus before hiding the active field. Read-only comparison can be closed while loading and keeps field labels visible during horizontal scrolling. Server settings separates routine status from actionable notices, and **Go to save** explicitly navigates to the save section without submitting it. Settings and metadata submissions restore focus or focus a contextual result/error summary. Server errors have no field identifiers, so they are not guessed into individual fields. Uncertain metadata saves retain the draft and instruct users to inspect saved values before resubmitting.

Each reader panel closes when keyboard focus leaves it; Escape closes it and returns focus to its summary. Page controls follow the same logical order at every width: Previous, Next, Position, Go. On narrow screens Position and Go wrap below the navigation buttons without changing tab order.

Application labels, help text, and server messages call collection files **comicbooks**, not archives. Technical identifiers and format names still use archive terminology where appropriate.

Administrators can open **Move / reorganize** directly from Book details, or select comicbooks and use **Actions → Organize selected**. Both create publisher folders automatically and require an exact-path preview before moving; the bulk window supports folder and filename templates. See [Rename, move and recovery](#rename-move-and-recovery). The separate intake workflow below combines processing and organization in one explicit acceptance.

Resized page-organizer thumbnails remain a backend recommendation: the thumbnail API serves covers, not arbitrary page previews. Full-resolution organizer images remain supported.

### Archived and Unsorted locations

**Archived and Unsorted locations:** set the optional **Archived** and **Unsorted intake** paths under Server settings → Libraries, then save and restart. The configuration keys are `ArchivePath` and `UnsortedPath`; regular roots remain in `Libraries`. All paths must be separate and non-overlapping. Existing settings without these optional paths continue to work.

Normal library browsing excludes both areas. Choose **Archived** or **Unsorted** in the browse menu to open that collection. All areas are scanned and watched. **Move / reorganize** and **Organize selected** offer Library, Archived, and Unsorted destinations; reviewed moves change the comicbook's area immediately while preserving its identity, contents, private data, and list memberships. Scanning and matching never move files; **Accept** explicitly authorizes intake processing.

Initial indexing runs in the background; comicbooks appear as they are imported. Already indexed comicbooks remain readable during scanning: page-order reads retain database/source validation without waiting for the whole scan. Moves and page-order edits retain their existing scan/write locking.

The books, book-groups, and book-filters APIs accept `location=library|archived|unsorted`, defaulting to `library`. Area scope applies before search/list filtering, grouping, counts, publisher choices, and pagination. Smart-list editing previews the regular library; saved lists can be browsed within the selected area. Direct comicbook reading remains available in all areas. Run `web-checks/location-check.js` on an idle library page with a readable intake comicbook to check area navigation and stale-response isolation.

### Process comicbooks

**Process comicbooks:** administrators can select up to 100 comicbooks across pages in **Library**, **Archived** or **Unsorted**, then choose **Actions → Process selected**. In Unsorted, **Process Unsorted…** also queues the selection, or the current page when nothing is selected. Unsorted defaults to **Stack by → None**; grouping and stacking can still be changed manually. Unavailable books remain accessible for interrupted-operation recovery. The queue clears when closed or when leaving the page, but processing status persists. Book details → **Processing status…** reopens that history without starting new processing.

For each book, check the editable series, issue, year, volume and publisher hints extracted from its filename, existing metadata and dated/weekly folders. Choose **Comic Vine: Find matches** or **Metron: Find matches** to search only that provider; no server-wide provider selection or restart is needed to switch searches. Results rank candidates by series, normalized issue number, release year (cover year when release date is unavailable), publisher and volume hints. A year-shaped volume hint matches the run start year; an ordinal matches Metron's series volume number or an explicit volume number in Comic Vine's series name. Scores express rank, not probability. With auto-accept off, you review every match. Warnings disclose ambiguous, weak, missing or truncated results. Refine the series or use an exact series URL when needed. Provider failures never clear catalog metadata or silently fall back to the other provider.

- **Metron:** searches issues directly by series name and optional issue number in one request, ranks the first 100 returned issues, and returns only the top five matches. Name searches use the returned series, issue number, dates and volume information; publisher is unavailable and does not influence their ranking.
- **Comic Vine:** searches the first 10 volumes, selects the three closest series/publisher/volume matches, and considers up to 20 matching issues in each. Newer volumes win equally strong shortlist matches; an issue-year hint favors runs that had started by that year.

For equally strong matches, newer series start years take priority when ordering candidate results. Series, publisher, volume and issue-date match quality takes precedence over recency. Unknown or invalid start years receive no recency preference. This applies to both Process comicbooks and Find metadata. The Year hint remains an issue-date ranking signal, not a series-start-year filter.

If name matching misses the intended run, paste an HTTPS series-page URL, keep the desired **Issue number**, and choose the matching provider's button. **Metron: Find matches** accepts `https://metron.cloud/series/{id}/`; **Comic Vine: Find matches** accepts Comic Vine series URLs ending in `/4050-{id}/`. These select that exact run even when existing year or volume hints refer to an older one. Issue URLs and URLs for the other provider are not accepted.

Metron name matching does not fetch series search pages or series details. One issue-search request supplies the candidates; acceptance fetches full issue details, including publisher and credits, in one additional request. Thus a name match plus acceptance uses two uncached Metron API requests. Candidate publisher labels remain unknown until acceptance; the Publisher hint does not affect Metron name-search ranking. Exact-series matching still fetches the selected series before its issues, so matching plus acceptance uses three uncached Metron requests. Cached responses can reduce these counts, including reuse of issue details between intake preparation and processing. Acceptance verifies membership in the selected series. Series, publisher, run start year and credits come from the provider, never the browser.

Candidate results include lazy-loaded cover thumbnails for visual comparison. Images load directly from the HTTPS `static.metron.cloud/media/`, `metron.cloud/media/` or `comicvine.gamespot.com/a/uploads/` hosts without a referrer or API credential; missing or failed covers show **Cover unavailable** and never prevent acceptance. **View candidate**, beside **Accept**, is a button-styled link opening the provider page in a new tab.

Choose a **Destination**—a regular Library or the configured **Archived** folder—then **Accept & process** on the correct candidate. Unsorted is not a processing destination. Acceptance prepares and processes the comicbook directly, without a separate review or confirmation step. Preparation still validates the source and destination; processing requires that fresh revision, including the selected destination. Processing saves available nonempty provider fields to the shared catalog, embeds metadata, creates publisher/series folders, and renames/moves the comicbook. Missing provider fields, custom values, unknown XML, nonmetadata entry contents, physical page identities, saved page order and private account data remain intact. The provider run's start year supplies `Volume`; processing uses the valid release date before the cover date.

Acceptance immediately brings a highlighted progress panel into view, showing the comicbook and its queue position. Indeterminate progress distinguishes preparation, processing and checking a saved outcome after an error; no percentage or remaining time is invented. Reduced-motion preferences keep the phase text visible without the animated bar. Cancelling preparation or finishing a request clears the indicator; queue advancement, failure handling and processing safeguards are unchanged.

Naming follows `Publisher/Series/Series Vol.VolumeYear #01 (May, 2025).cbz`: whole-number issues are padded to at least two digits; fractional/special numbers remain unchanged. Volume stays in the filename, not the series folder, and falls back to publication year, then `Unknown`; missing month falls back to year, and missing date to `Unknown Date`. Missing publisher or series uses `Unknown Publisher` or `Unknown Series`. Unsafe filename characters are sanitized. Existing destinations receive ` [2]`, ` [3]`, etc.; nothing is overwritten. CBZ/ZIP retain their format; CBR is converted to CBZ. Other formats are refused unchanged.

Only after verified output publication and catalog commit is the source removed from its original location, **including the original CBR**. This cannot be undone. Allow space for staged output.

Preparation is read-only and cancellable. Source, catalog, provider, destination and security changes invalidate it. Once processing starts, dismissal/navigation are guarded and mutations are not cancelled or automatically retried. **Refresh processing status** reconciles lost responses; **Recover interrupted processing** rolls back verified uncommitted output or finishes committed source cleanup. Changed ownership/content/security blocks automatic recovery; retain all files for administrator inspection. Unverified partial staging is retained untouched and identified in status. Completed books stay completed in the current queue; opening a new queue permits explicit reprocessing. An earlier completed operation is not treated as success for a new attempt.

The matching window starts with the queue scope and selectors, without an introductory workflow paragraph. It shows the current comicbook's own cover in a 180 × 270 px area to the left of **Editable search hints**, preserving its proportions and vertically centered beside the hints box, stacking above the hints on narrow screens and updating when the queue selection changes. Unavailable thumbnails show **Cover unavailable**; provider candidate covers remain separate.

After **Accept** completes successfully, the window automatically selects the next unfinished comicbook, loads its cover and search hints, and focuses the queue dropdown. Completed entries are skipped; reaching the end wraps to any earlier unfinished entry. Advancing never searches or accepts a match automatically. The window closes and returns focus to the library only after every queued comicbook has completed successfully, including a single-book queue. Failed, interrupted or unknown outcomes remain open for inspection/recovery. Opening completed processing history does not auto-close it. `web-checks/intake-queue-check.js` verifies two real operations on disposable comicbooks, automatic advancement without processing the next item, keyboard focus, and closing after the last success.

Organization currently requires Linux. Source owner/group/mode are preserved; supported `system.nfs4_acl` attributes are copied and verified exactly. Other source/output-file extended attributes or unsupported permission arrangements are refused rather than discarded. Destination-folder attributes such as `user.DOSATTRIB` are left untouched and included in preparation's stale-change checks, not restricted to the source-file allowlist. This is native processing within Panel Haven, not another Flask service or an automatic match-approval worker.

`GET /api/books/{id}/intake` and `POST /api/books/{id}/intake/matches` remain administrator-only, read-only endpoints. `POST /api/books/{id}/intake/prepare` accepts provider issue/volume IDs and a regular-library root index; `/intake/process` additionally requires its revision and explicit confirmation. `GET /api/books/{id}/intake-processing` and `POST /api/books/{id}/intake-processing/recover` expose persisted status and confirmed recovery. All are administrator-only and accept no client filesystem paths. `web-checks/intake-check.js` requires a disposable server, fresh fixture and real provider key: matching failures/ties are simulated, but metadata retrieval, processing, concurrent-edit rejection and lost-response reconciliation use the real application. C# checks cover format preservation/conversion, collisions, security refusal, interrupted transitions, recovery and relocation.

### Editors and routes

Metadata editing uses a full page with all field groups and custom values visible together, plus field search and a checked-fields filter/summary. Filtering never removes checked changes from the draft. Move/organization destinations and account drafts are protected from accidental dismissal.

The existing `#library`, `#reader/<id>` and `#settings` routes remain supported. `#unsorted` opens intake; reader links may carry `?location=library|archived|unsorted` to preserve the return area across reloads. Other search, filters and library pagination remain in-memory rather than bookmarkable URL state.

## Library maintenance

### Missing issues

**Missing issues report:** in **Library maintenance → Show → Missing issues**, administrators can review inferred issue-number gaps for all named series. Each row shows the series, volume (or **Volume unknown**), missing number or consecutive range, and Library/Archived/Unsorted location. Volumes and locations are evaluated separately using the same whole-number gap rules as series placeholders; existing catalog entries count even when their source files are missing or unavailable. The report is paginated by gap, not by individual missing number, and does not apply the catalog's search, list, or reading-status filters. Refresh after imports or metadata edits to update it. `GET /api/maintenance?kind=missing-issues` is administrator-only and accepts `page`, `pageSize`, and optional `ignored=true` to show only ignored series. Each report item includes a nullable numeric `volume`.

**Ignore** hides every gap for that exact series name from the normal report across all volumes and locations. The setting is saved in the catalog, survives restarts, and is shared by administrators. Turn on **Ignored** to view hidden series with current gaps, then choose **Unignore** to restore them. Filtering happens before pagination. Comicbooks, metadata, and normal library browsing—including series gap cards—are unchanged. Administrators can set the preference with `PUT /api/maintenance/missing-issues/ignored-series` and JSON `{ "series": "Series name", "ignored": true }`; use `false` to restore it.

Each missing-issue row has a **View series** button. It closes maintenance and opens that exact series and volume in the row's location, sorted by issue number ascending. Previous advanced rules are replaced with the matching Volume rule (Not set for unknown volume). Search, reading-list, publisher, rating, availability, and reading-status filters are cleared so they cannot hide the run; reader-save and settings-discard protections still apply. Run `web-checks/missing-issues-check.js` on an idle Library page as an administrator with at least one report row to verify run-specific navigation and focus.

**Find** on missing-issue cards and report rows opens `https://getcomics.org/?s=` in a new tab, with the series and issue number safely encoded as the search query. Card buttons match the width and row alignment of neighboring **Details** buttons, including when titles wrap. Grouped ranges search their first missing issue. This opens an external search only; it does not download or import comicbooks automatically.

### Missing files, duplicates and folder watching

- **Missing versus unavailable:** an inaccessible root, unsafe path or invalid source is unavailable. A file absent beneath an accessible root is marked missing. If an unmounted volume leaves an accessible empty directory behind, that looks like deletion to the scanner. Verify the expected volume is mounted before using **Remove catalog entry**, **Remove all**, or permanent deletion. Scanning alone preserves metadata, progress, bookmarks and list membership.
- **Explicit removal:** administrators can open **Library maintenance → Missing files** and confirm **Remove catalog entry** for one record or **Remove all** for every missing entry across all report pages. The server rechecks each file's absence under a safe accessible root and refuses concurrent scans or reappeared/inaccessible sources. Bulk cleanup collects the entries before deleting any, then removes them sequentially; it stops on the first failure or unconfirmed response, retains earlier completed removals, and never retries automatically. Controls and dialog dismissal are blocked during cleanup. Removal permanently deletes shared metadata and every user's progress, bookmarks and list memberships. It never deletes source files or removes unavailable-location records. Nothing is automatically removed. `web-checks/missing-removal-check.js` verifies cancellation, multi-page cleanup, busy guards, lost-response stopping and preservation of an available comicbook on explicitly disposable fixtures.
- **Exact duplicates:** the maintenance report groups available archives by SHA-256 of their complete file bytes and displays each location. This is not title, cover or decompressed-page similarity. Hashes are computed on new/changed imports and backfilled once for old records. Missing/unavailable records retain their last validated hash as relocation evidence but never participate in current duplicate reports. Duplicate groups may continue across report pages. Present duplicates have no removal button.
- **Compare copies:** administrators can compare a selected duplicate with up to three other copies side by side, paging through peers while keeping the selected copy visible. The comparison includes scalar/custom metadata, physical page counts, relative locations and **your own** progress and ratings; it never exposes another account's reading state. Differences are highlighted. Identity is based on the last scan's archive hash, not a fresh file verification. Comparison does not edit metadata, merge records or delete files.
- **Folder watching:** native watchers debounce bursts for roughly two seconds; events during a scan queue one follow-up. Startup reconciliation recovers offline changes. A roughly one-minute reconciliation recreates watchers and recovers missed events, overflow or disconnected roots when scanning is idle. State-directory changes are ignored. Cancelling stops the current burst, not watching permanently; later events or reconciliation can start another scan. Manual scanning remains available.
- **Groups and stacks:** series, publisher, or folder can independently define collapsible sections and openable stacks. Arrangement, page size, and compatible filters retain the opened stack; changing search, grouping, stacking, reading list, or catalog area resets it. Search, reading lists, status, publisher, rating, and availability filters apply before counts and pagination. Section and stack keys are exact and case-sensitive; blank metadata gets its own labeled section or stack. Folder keys use `Library N/relative/path`, where N follows the configured, deduplicated library-root order; absolute server paths are not exposed.


## Reader controls

Mode, fit, zoom, reading direction and the **Cover alone** option are saved per account on the server and restored across sessions/devices. Rotation, brightness, contrast and skipped page types are saved the same way; existing accounts retain their previous settings on upgrade. Fullscreen is temporary and depends on browser support. Preferences, bookmarks and reading progress are saved separately; failed writes expose retry controls and prevent silently leaving with unsaved changes.

The branded site header is hidden while reading and returns when you leave the reader. Use **Library** to return to the catalog and its account/menu controls.

The reader fills the available viewport width while preserving the selected page-fit mode and image proportions. Use **Hide controls** for more reading space and **Show controls** to restore the toolbar. Previous, Next, Position and Go share that row on wide screens; the groups wrap on smaller screens. Display settings opens a scrollable panel beneath the toolbar containing image controls and page-type skipping. **Bookmarks** opens personal and embedded bookmarks. It remains usable in fullscreen. There is no visible title bar or page-description line. The book title and page description remain available to screen readers, and the book title appears in the browser tab. Successful progress saves clear their status instead of leaving a saved/completed message; save failures and **Retry progress save** remain visible outside the menu. If progress still cannot be saved, **Leave without saving progress…** requires confirmation and does not discard pending bookmark or preference changes. Page-turn keyboard shortcuts apply only while the comic surface is focused, leaving normal scrolling keys available elsewhere. Skip to content focuses the current page without navigating away. An image failure retains its Retry action but no longer blocks turning past that page in spread mode.

Reader navigation uses consistent CSS chevrons rather than text arrow glyphs. Previous/Next icons reverse for right-to-left reading; Library keeps its back-pointing icon. End-of-series status such as **No more issues** shows no forward arrow.

Mode and skip changes retain images and in-flight loads still needed by the new view rather than downloading them again. Distant continuous-mode pages are still released, and leaving a comicbook releases all of its image resources.

### Reading modes and display options

- **Single page:** previous/next buttons and reading-position jumps. With the comic surface focused at 100% reader zoom, left/right arrows turn pages, reversed in RTL; Page Up/Down also turn pages in paged modes. Dominant horizontal single-finger swipes retain the same page-turn behavior.
- **Two-page spreads:** fixed logical pairs, optionally preceded by a standalone first-page cover. RTL reverses their visual order. If either member is landscape, both members of that pair are displayed separately; later pairs do not shift. An unmatched final page appears alone. A normal spread records its last sufficiently visible logical page so resuming restores that spread.
- **Continuous:** scroll inside the page area. Nearby pages load with at most three image requests/decodes in flight; distant images are released while placeholders retain their dimensions. Progress follows sufficiently visible, successfully decoded pages—not prefetched images. Page jumps and mode changes preserve the reading position; initial placeholder dimensions are estimated until the image is decoded.
- **Zoom/pan:** zoom is relative to the selected fit mode. Enlarged pages use native horizontal/vertical scrolling. Touch pinch zoom remains native; swipes are disabled during reader/browser zoom, multi-touch and continuous mode to avoid accidental page turns.
- **Fullscreen:** the reader controls and errors remain inside the fullscreen view. Leaving the reader exits fullscreen. Unsupported browsers show a disabled fullscreen control.
- **Rotation and color:** choose 0°, 90°, 180° or 270°; brightness and contrast accept 50–200% (100% is unchanged). Rotation adjusts fitted dimensions and landscape-spread splitting rather than cropping the image. **Reset visuals** restores rotation to 0° and brightness/contrast to 100%, without changing mode, zoom, progress or skip filters.
- **Bookmarks:** open **Bookmarks**, name the current physical page under **My bookmarks** and choose **Add / update bookmark**. An unsubmitted name stays bound to the labeled physical page while you turn pages or scroll continuously; Save targets that page, and **Discard name** returns the editor to the current page. Leaving warns before discarding an unsubmitted name. Drafts are not stored or shared across books/accounts. Each account has one named bookmark per page; use its button to jump or **Delete** to remove it. Embedded ComicInfo bookmarks appear separately as read-only jumps. Personal bookmarks survive reloads; bookmarks beyond a shortened archive's current page count are hidden.
- **Page types and skipping:** the reader shows embedded ComicInfo classifications and lets you skip selected types, including covers, advertisements, previews and deleted pages. Missing, unknown or ambiguous metadata stays visible rather than being silently skipped. Explicit valid Page records with no Type use ComicRack's Story default. Physical page numbers do not change; spreads keep fixed pairs of the saved reading order and omit skipped members.
- **Explicit jumps:** entering a skipped reading position or jumping to its physical-page bookmark temporarily reveals that page. Previous/Next still follow skip filters. With every page skipped, the reader shows an empty state without updating progress; **Show all page types**, a filter change or an explicit jump restores a view. Completion is recorded when the final included page in reading order is actually visible and decoded, not merely skipped or prefetched.

Page errors have individual retry buttons and do not advance saved progress. The **Position** field retains an unfinished typed jump while asynchronous images/progress updates arrive.

### Continue to the next issue

At the last included page or spread, **Next** becomes **Next issue** and opens the next available comicbook in the same exact series and catalog area (Library, Archived, or Unsorted), using the catalog's natural issue-number order. Gaps and duplicate copies of the same issue number are skipped; blank series/issue numbers are not guessed. The next comicbook opens through the normal reader route and resumes its saved position. Progress, preference, and bookmark save failures still prevent leaving the current comicbook. With no successor, the button displays **No more issues**. Lookup failures offer **Retry next issue** rather than claiming the series has ended. Merely reaching the end never opens another comicbook automatically.

The authenticated, read-only `GET /api/books/{id}/next-issue` endpoint returns `{id: string|null}` and does not change progress. `web-checks/next-issue-check.js` exercises real single-page, spread, and continuous transitions, metadata-driven successor invalidation, lookup/save failures and stale responses. Run only as an administrator on a disposable server: set `window.panelHavenNextIssueCheck = { disposable: true, bookIds: [issue1Id, issue2Id, issue3Id] }` for a same-series chain numbered 1–3, with three portrait pages each in ordinary order and no later issue. The check writes real reading progress/preferences and temporarily edits the first comicbook's Series and Number, restoring them afterward.

### Organize page order

Administrators can choose **Edit pages & bookmarks** in book details, including while reading. Each position card contains its page type and embedded bookmark controls; cards use a responsive grid that stacks on narrow screens. Drag a thumbnail onto another position, or use its **Move earlier / Move later** buttons with keyboard or touch. Cards show both reading position and original physical page number. Page details stay attached to the physical page when reordered. Thumbnails load lazily from existing page endpoints.

Failed organizer thumbnails offer **Retry thumbnail**, which reloads only that physical page image without resetting order, page types, or bookmark drafts. Retry is blocked during editor loads/saves and while its image request is pending. Typing a bookmark updates draft/save state without rewriting controls on every page card.

**Save changes**, available above and below the page list, saves the current order, page types and embedded bookmarks together from one action. **Reset changes** discards unsaved edits and reloads the saved order and page details; it does not restore original comicbook order or erase saved bookmarks. Reset asks before discarding a draft. Closing also warns about unsaved edits, and editing, closing and resetting are blocked while a save is running.

Save retains the existing revision and validation checks, preparing page metadata automatically before committing it, then saving any changed order. These remain separate catalog operations, not one atomic transaction. A later failure reports any confirmed page-detail save, retains the unsaved order draft and blocks uncertain retries until **Reset changes** reloads the server's state. Reset also refreshes the active reader after an uncertain commit. `web-checks/page-editor-check.js` exercises real combined saves, physical-page identity, busy guards, cancelled reset and recovery from a lost response after a real commit on a disposable book with at least two pages; its header documents the browser-console configuration.

The order is shared by all readers and stored only in the catalog. Archive bytes, ACLs, embedded ComicInfo page indices, image URLs and each account's physical bookmark/progress IDs are unchanged. Single, continuous and spread modes use the saved order; **Position** selects a reading position while labels identify its physical page. New readers start at the first ordered page, existing readers resume their saved physical page, and completion follows the final included reading position. Applying an order from the active reader keeps its current physical page.

Orders are bound to the scanned archive hash and page count. Changed source bytes invalidate custom order, including metadata write-back even when the page count is unchanged; externally changed sources must be rescanned before organizing. Unchanged scans, byte-identical moves, offline root relocation and application-state backups retain order. Conflicting custom orders block duplicate merges rather than silently dropping either order. No archive page insertion, deletion, conversion or rewriting is performed.

Successful write-back refreshes the active reader's source pages, classifications and order while retaining its physical-page position and pending private-save guards. Editing Series/Number or moving the current comicbook also invalidates its cached Next Issue lookup.

## Metadata and reading lists

Open book details and choose **Edit metadata**, or select books across library pages and choose **Edit selected metadata**. The editor opens as a full page with common fields visible and collapsible groups for other fields, using responsive columns instead of a modal window. Optional field search and checked-only filtering do not discard edits. **Back** returns to the originating view, restoring book details or the Unsorted queue when applicable; browser navigation, sign-out and password changes protect unsaved drafts and block departure during a save. Only checked fields/custom keys change; unchecked values are preserved. Blank is an explicit empty value; **Remove / reset** removes the field or custom key. Bulk updates are transactional: an invalid value or missing book rejects the whole request. Only administrators may edit shared metadata.

Toolbar bulk edits—including a selection of one book—require **Preview checked changes**, then **Apply reviewed changes**. These buttons sit together above **Review exact changes**, before the editable fields. The preview lists actual before/after values for each book, distinguishing absent/removed fields from explicit empty strings and showing unchanged books. Editing the draft invalidates the preview. If metadata changes elsewhere before applying, the entire request is rejected; your draft remains available for a new preview. Single-book editing from details/report retains its direct save flow. No-op edits do not mark books as edited.

The editor covers scalar ComicInfo fields and ComicBook `CustomValuesStore` custom values, preserving unknown XML, attributes and nested page structures. Custom names are case-insensitive. Literal `&#44;` and `&#61;` strings are rejected because the upstream custom-value encoding cannot represent them unambiguously. Declared metadata page count does not change the reader's actual archive page count. Embedded page structures and legacy progress are not editable through this form.

In **Edit pages & bookmarks**, change page types and bookmark labels directly on their position cards, then choose **Save changes**. The same action saves any order changes; **Reset changes** reloads both saved order and details. Concurrent catalog changes reject stale writes without discarding the unsaved draft. Blank removes the explicit attribute; an existing Page record without Type defaults to Story. Duplicate/invalid page indices are refused rather than guessed. Saving never changes image bytes, personal bookmarks or reading progress.

Saved page edits immediately drive reader labels, embedded bookmarks and skip filters. Only the explicitly edited Type/Bookmark attributes become write-back intent; unrelated source page attributes and extensions remain intact. Use **Write metadata** to deliberately write those edits to CBZ/ZIP; this cannot be undone. Supported non-ZIP formats can embed saved edits through explicit CBZ source replacement; direct write-back in their original format is unavailable.

Administrators can open **Validate metadata** for a read-only, paginated report of missing series/issue numbers, malformed or impossible publication dates, and potential publisher/creator name variations. Issue numbers remain text. Blank/-1 dates are unknown; partial dates are allowed, including February 29 when the year is unknown. Name checks compare case and whitespace within each field; creator entries are comma-separated, with ordinary separator padding ignored. They do not infer identities, correct spelling or change values. Reports analyze current catalog metadata on demand without opening archives or caching stale findings. Use the report's details/edit buttons to inspect a book.

Metadata export remains available through authenticated `POST /api/books/metadata/export?format=json` or `?format=csv`, with a JSON body containing `bookIds` for up to 100 books. JSON includes scalar/custom values and the stored ComicInfo/ComicBook XML, preserving unknown embedded fields. CSV contains stable scalar columns and a `CustomValues` JSON column, with standard comma/quote/newline escaping. Potential spreadsheet formulas receive a leading apostrophe, including values with leading whitespace/control characters; JSON preserves the original values.

Downloads are named `panelhaven-metadata.json` and `panelhaven-metadata.csv`.

Exports contain no application-account IDs, private ratings/progress or catalog filesystem paths. Raw embedded XML and custom metadata may themselves contain legacy paths or other source-provided information; review exports before sharing. Unknown selected IDs reject the whole export rather than silently dropping books. Reports, previews, exports and ordinary metadata edits never alter source files.

### Metadata provider search

Administrators can open **Find metadata** in book details and choose **Comic Vine: Find matches** or **Metron: Find matches** to search [Comic Vine](https://comicvine.gamespot.com/) or [Metron](https://metron.cloud/) respectively, using the same editable hints, current-book cover, ranked candidates and candidate covers as **Process selected**. Matching is available for regular Library, Archived and Unsorted comicbooks. The hint extraction, ranking rules and provider-specific search limits are described under **Process comicbooks** above; searching never accepts a candidate automatically.

Under **Server settings → Metadata providers**, enter either or both API credentials, save with your administrator password, then restart the server to apply credential changes. Metron uses an API token generated in your [Metron account](https://metron.cloud/); Comic Vine uses a key from its [API page](https://comicvine.gamespot.com/api/). Credentials are stored independently: replacing or clearing one never changes the other. Initial environment configuration uses `Metron__ApiToken` and `ComicVine__ApiKey`; saved settings take precedence. There is no global provider selector. Old saved selections are ignored, and existing Comic Vine keys remain Comic Vine keys, never reused as Metron tokens. Searching another provider does not rewrite existing catalog metadata.

Never put credentials in browser source, shared URLs, or source control. Each Match button is disabled independently when its provider lacks a credential; the configured provider remains usable. There is no automatic fallback. The rest of the library remains usable. The server sends search terms and selected provider IDs, not comic files or filesystem paths. Only the requested provider's fixed HTTPS API is contacted; redirects are refused, responses are size/time bounded, and upstream errors are sanitized. Metron uses Bearer authentication; Comic Vine requires its API key in the upstream query string, which is never returned to the browser.

**Accept** immediately applies the selected candidate's nonempty supported fields to the catalog, with no second review or confirmation step. Keep this label and one-click behavior unless explicitly requested otherwise. The client obtains a fresh revision before saving; concurrent metadata changes reject the save rather than being overwritten. It uses the same run-start `Volume` and release-date precedence as Process Unsorted, but never embeds metadata, converts, renames or moves the comicbook. Missing provider fields, custom values, unknown XML and private reading data remain intact. The window closes after a confirmed save and refreshes book details; failed or uncertain saves remain open and are never automatically retried. Source write-back remains a separate explicit operation.

The two Match buttons are the provider-search workflow; the separate manual volume/issue browser has been removed. To edit individual fields yourself, use **Edit book metadata** in Book details. Matching and full metadata support safe Metron and Comic Vine links.

`GET /api/books/{id}/metadata-matches` reads hints. `POST /api/books/{id}/metadata-matches/matches?provider=comicvine|metron` and `POST /api/books/{id}/intake/matches?provider=comicvine|metron` rank candidates using the existing hints JSON body. These administrator-only searches are read-only. `GET /api/metadata-provider/status` returns `{ "providers": [{ "provider": "comicvine", "configured": true }, { "provider": "metron", "configured": false }] }`, with each boolean reflecting its running credential. Provider volume, issue and metadata endpoints require an explicit `provider` query parameter. Candidates retain their `provider` identifier; metadata retrieval and intake prepare/process requests must use that candidate's provider (the latter in the JSON body). Missing or unknown providers are rejected with 400 without fallback. Processing revisions bind the provider as well as the selected issue, so changing provider after preparation rejects processing with 409. The `/intake` matching and processing routes accept safe configured Library, Archived and Unsorted sources; destinations may be regular libraries or Archived, but not Unsorted. Metadata-only acceptance uses the existing catalog preview/apply endpoints.

Each provider has an independent in-memory cache of up to 32 entries for five minutes, request pacing and cooldown. There is no local hourly request cap; Metron requests remain spaced at least three seconds apart and Comic Vine requests at least one second apart. HTTP 429 responses, or Comic Vine API status `107`, trigger a one-minute cooldown for that provider, extended when HTTP `Retry-After` requests a longer wait. Cached responses remain usable during cooldown; failures are not automatically retried. The caches and cooldowns reset on restart, but providers' limits do not. Other applications using your account also consume its allowance.

Review [Metron's API documentation](https://github.com/Metron-Project/metron/blob/master/api/README.md), [Comic Vine's terms](https://comicvine.gamespot.com/api/) and applicable content attribution/licensing before reusing or exporting provider-derived metadata. Comic Vine requires non-commercial use and attribution. Matching remains manually initiated, one comicbook at a time; no automatic approval or bulk scraping is included. Candidate covers are displayed from the provider, not imported into comicbooks.

Provider links remain within metadata matching workflows; the application-wide attribution footer is omitted.

### Downloading comics as CBZ copies

Any signed-in reader or administrator can choose **Export CBZ** in book details or **Download Selected** for up to **100 selected books**. One book produces a CBZ; multiple books produce one ZIP containing numbered, uniquely named CBZs. Each complete download is limited to **1 GiB**; select fewer or smaller books if it exceeds that limit.

Exports contain supported page images byte-for-byte in the saved reading order, encoded by numbered filenames. Catalog ComicInfo metadata is included with page indices, embedded bookmarks/types, preferred cover and page count adjusted to the exported order. Unknown shared XML extensions survive. Shared custom values use a newly constructed minimal `ComicBook.xml` containing only `CustomValuesStore`; the original legacy document is never copied. Application-private progress, ratings, bookmarks, lists and preferences are excluded, as are known legacy reading-state fields. Shared metadata/custom values can still contain source-provided personal information; review before sharing.

CBZ/ZIP, CBR/RAR4/RAR5, CB7/7z and CBT/TAR sources use the same safety limits as reading. Unsupported images and unrelated source attachments are not included; this is a comic conversion, not an exact source copy. Images are not transcoded. Source files, ACLs, catalog records, saved page order and private data remain unchanged.

Choose **Download CBZ / Download ZIP** explicitly. Preparation is indeterminate while the server stages and verifies the complete output on private disk; transfer then reports received bytes. The browser receives the complete file before handing it to its download manager. Allow server and browser storage space. Cancel, Close, Escape or navigation abort an active request; partial files are not offered as downloads, temporary server files are removed, and errors retain selection for manual retry.

Exports capture a coherent shared metadata/order snapshot and verify source hashes before and after copying. Changed, missing, unsafe or invalid sources reject the entire selection rather than silently omitting books. A saved order tied to different source bytes is refused. Export itself does not rescan or change catalog availability.

### Converting and replacing a source

Administrators can open **Book details → Convert to CBZ** for an available CBR/RAR, CB7/7z, or CBT/TAR comicbook, then choose **Review conversion…**. Review the actual source, destination and warnings before selecting **Convert to CBZ** to apply the checked revision. **Cancel** discards the review without replacement. The destination keeps the same folder and filename stem with a `.cbz` extension. An existing file or reserved catalog destination is never overwritten; resolve the collision before trying again. CBZ/ZIP sources use the direct metadata write-back action instead. Page metadata, page order, metadata write-back and conversion actions are directly available in Book details, without a tools disclosure.

The conversion window uses a short same-folder/saved-metadata summary and an explicit **This cannot be undone** warning; processing status and recovery controls remain available.

Conversion embeds **saved catalog metadata**, not unsaved editor drafts. Unknown XML, nonmetadata entry contents, physical page names and bytes remain intact; images are not transcoded. The existing book ID, private progress, ratings, bookmarks, lists, saved page order, and page annotations are retained. Unlike download-only export, conversion does not reorder or renumber the physical pages or discard attachments.

The application stages and verifies the CBZ, publishes it without overwriting another file, commits the same catalog record, and only then removes the original source. **Source replacement cannot be undone.** Stale metadata/source previews and unsupported permissions are refused. Once the operation is reserved it finishes independently of a disconnected browser; do not change the source externally. If delivery of the response fails, the UI checks persisted status rather than automatically repeating the conversion.

Use **Processing status…** in Book details to recover interrupted processing. Recovery finishes verified source cleanup after a catalog commit, or rolls back verified output while retaining the source before a commit. If ownership or source bytes changed, automatic recovery is refused.

Source replacement uses the existing **Linux** file-security and recovery workflow. The application needs permission to read the source, create the CBZ, and remove the original; conversion does not bypass permission errors. Supported owner/group/mode and NFS4 ACLs must round-trip correctly; unsupported security arrangements are rejected. Allow disk space for the staged CBZ. Other platforms remain unsupported for source replacement; read-only downloads remain available.

### Explicit comicbook write-back

Administrators can open **Write metadata**, immediately after **Find metadata** in Book details, then click **Write metadata** in that window. Source and saved-metadata checks run automatically before writing; there is no separate write-preview button or confirmation checkbox. Unsaved catalog drafts must be saved or discarded first. Only CBZ/ZIP comicbooks support direct metadata writing; non-ZIP sources require the separate convert-and-replace action above. This is a single-book operation, never an automatic scan side effect. Unknown metadata remains intact. Nonmetadata entry payloads remain unchanged, but ZIP compression/container bytes may change.

Preview revisions bind the current archive bytes and catalog metadata. Changed sources, stale catalog edits and unsafe paths are rejected rather than overwritten. A validated same-directory temporary ZIP replaces the source atomically. Catalog refresh retains book identity, catalog edits, lists and each account's private data. Before publication, the catalog is durably marked unavailable so interrupted finalization cannot serve stale pages; preserve the current source and rescan to reconcile it. Published replacement bytes cannot be rolled back by this operation. No-op writes do not modify files.

For older books imported solely from a namespaced `ComicBook.xml`, rescan before publishing metadata. Unedited entries can be rebuilt from the source. If PanelHaven still reports an ambiguous legacy projection, preserve a state backup and the original archive for reconciliation; do not clear catalog edits to force a write.

Comicbook backup creation, history, restore, original downloads and backup exports have been removed. The former comicbook-backup API routes are no longer available. Application/database backups and their scheduled timer are unchanged; they do not contain comicbook files. Protect source files separately if external recovery is required.

Replacements require space for staged output. Replacement payloads are flushed; Linux also flushes containing directories. Atomic replacement does not protect against storage failure, and Windows directory power-loss durability remains unverified. Do not modify comicbooks externally during an operation: portable filesystem APIs cannot atomically coordinate an unrelated writer.

Writing is supported on Linux and Windows (Windows remains unverified). Linux metadata writes preserve owner/group/mode and the exact `system.nfs4_acl` bytes. ACL fingerprints bind the checked revision; staged security is verified before publication and published security is checked before catalog commit. Conversion and metadata writing share the same verified permission copier. Other extended attributes, unsupported ACL arrangements, or an ACL that cannot round-trip exactly are refused rather than stripped. Other Unix platforms remain unsupported. Normal read-only library access is unaffected.

### Reading lists

Every account may create its own lists. Select books in **All books**, choose a manual list and **Add selected**; select that list to remove members or use **List order** and move buttons. Moves use the full list, including members on other pages or hidden by filters. Deleting a list never deletes books or progress. Changes to the selection made while a list operation is pending are retained when it finishes.

Open a series stack and choose **Add series to list…**. Choose **Create new smart list…** to preview and save a new list prefilled with **Series equals** and, when scoped, **Publisher equals** (or **Publisher Not set**). Or choose an existing smart list and **Add to smart list** to include the series alongside its existing matches. Manual lists are not offered here; their existing selected-book controls remain available.

Both choices include current and future matching issues across volumes and areas, using standard case-insensitive smart rules. Browsing location still determines which area is displayed. Adding to an existing list preserves its original rules as an alternative to the new series rule, including existing AND groups. Updates are atomic and repeating the same addition does not duplicate rules. If the combined rules exceed the existing 20-rule or four-level limits, the list is left unchanged; edit its rules or create a separate smart list.

Use **Manage list folders** to create, rename, move or delete private folders. Choose a parent to nest a folder; list selectors display full folder paths. Self-parenting, descendant cycles and another account's parents are rejected. Deleting a folder moves its direct lists to **Unfiled** and promotes its immediate child folders to the top level; their lists and deeper hierarchy remain intact. No lists, books, rules, ordering or reading progress are deleted. Existing folders become top-level folders on upgrade.

Smart lists accept 1–20 total leaf rules in nested **All (AND)** / **Any (OR)** groups. Use **Add group** to nest conditions, up to four group levels and twenty groups including the root; empty groups and mixed leaf/group requests are rejected. Existing flat lists retain their behavior. Advanced catalog filters and saved smart lists share the same fields and matcher. Text supports contains/does-not-contain, equality/inequality, starts/ends-with and Not set/Is set; `%` and `_` are literal characters, not wildcards. Numeric fields support ordered comparisons; unknown metadata numbers do not match numeric comparisons and can be found with Not set. Number retains its text operations and additionally supports natural ordered comparisons. Complete dates support calendar comparisons; reading status, series reading status and availability support equality/inequality. Additional metadata fields are read from catalog XML rather than duplicated indexed columns.

Use **Preview matches** before saving a smart list to see paginated results from the unsaved rules. Preview does not create or modify a list and uses the same matcher and your private progress/ratings as saved lists. Changing any nested rule or All/Any choice invalidates the preview; the browser requires a current successful preview before saving a smart draft. Results reflect the catalog at preview time, not a frozen membership: saved lists update on the next library load after metadata, scans, progress or rating changes. List kind cannot change after creation. Lists are native to this web app; legacy list import remains excluded.

In book details, the **Rating** dropdown and **Save rating** sit beside **Continue reading** (or **Read book**), wrapping on narrow screens. Values 1–5 are stars; **0 · Unrated** removes your rating. These ratings never alter shared metadata or another account's rating. Use **My rating** to sort or filter by an exact value, including unrated. Failed saves keep your selection for retry.

Select **Stack by → Series** for total comicbooks and a completion bar. Counts use your progress and the current section, search, list, and filters. Completion is the percentage of matching comicbooks explicitly completed, rounded down—not an estimate of pages read.

## Rename, move and recovery

Administrators can open a book's **Move / reorganize** action, choose a configured library, then enter a filename with the same archive extension. The publisher and series folders come from saved catalog metadata, not an editable destination path. Preview automatically creates missing destination folders without moving the comicbook. Review the exact source, destination, SHA-256 and conflicts, then choose **Apply reviewed move** to confirm; no separate checkbox is required. Editing the destination invalidates the preview. Every supported archive format can be moved without conversion; use **Organize selected** for a reviewed batch.

Single-book moves use exactly `<selected root>/<Publisher>/<Series>/<filename>`. **Organize selected** uses `<selected root>/<Publisher>/<expanded folder template>/<filename>`; a matching publisher prefix is not repeated, and a blank folder template falls back to the series name. Missing catalog publisher or fallback series values use `Unknown Publisher` or `Unknown Series`. Metadata-derived publisher and fallback series components use the same safe naming as intake: unsafe characters become underscores, surrounding whitespace and trailing periods are removed, and overlong components are rejected. Metadata tokens use these same rules without substituting missing values. Filenames are unchanged unless explicitly edited. Pending recovery follows the journal's exact paths, including legacy layouts.

- **No overwrite:** existing files, cataloged destinations and pending reservations block the operation, even when bytes match. Absolute paths, traversal, symbolic links and application-state destinations are refused. Automatic folder creation uses the same safe directory walk as the admin-only `POST /api/file-operation-folders` action, without following symlinks or changing existing directory permissions. That endpoint still accepts `{rootIndex, folder, bookId?}` and returns the canonical relative folder; with `bookId`, it creates the exact publisher/series destination, otherwise the requested folder.
- **Missing folders:** single and bulk move previews create missing destination directories; apply recreates them if they were removed after preview. Preview cancellation, conflicts or failed operations may leave empty directories, but preview never moves or rewrites comicbooks. Configured roots must already exist. Missing source folders are not recreated; restore them before retrying.
- **Identity and contents:** book ID, catalog metadata, page-edit intent and every account's private data/list memberships stay intact. Archive bytes do not change. Same-mount moves retain the original inode; cross-mount moves require space for a fully verified destination copy. The original is held until the catalog commit succeeds.
- **Linux only:** moves prefer native no-replace renames and flush files/directories. Filesystems such as NFS that reject that rename primitive use exclusive hardlink publication followed by unlink; existing destinations are never overwritten. Same-mount moves preserve the inode, owner, group, mode, modification time and every extended attribute/ACL, including `system.nfs4_acl`. Attribute fingerprints are checked before moving and during recovery.
- **Permission boundaries:** read-only files, external hardlinks and unsupported permission arrangements remain refused. Cross-mount transfers involving source attributes or destination-directory attributes/ACLs are unsupported. Metadata write-back can preserve verified `system.nfs4_acl` attributes but refuses other extended attributes. Never strip ACLs to bypass a refusal. Stop other programs from editing or moving the archive; these checks cannot coordinate arbitrary external writers.
- **No completed history or Undo:** startup removes existing completed move records. New records are deleted after a move, verified rollback or recovery finishes; only unresolved recovery records remain. Undo and its API routes are removed. The per-book file-operations endpoint returns pending recovery only, not historical moves. Current batch results are transient feedback, not a retained history.
- **Interrupted operations:** a durable journal reserves both paths against scanning/import and blocks removal, further moves and archive writes. Open the same book's move dialog even if it is unavailable, then choose **Preview pending recovery**. Uncommitted moves are canceled back to the verified original; committed moves finish verified cleanup. Recovery accepts temporary hardlinks only when every link is accounted for by that journal's exact paths and identity; changed ACLs, extra links or unrecognized files block cleanup. Unknown staging files remain untouched, with their paths reported in recovery conflicts and their journals retained until resolved. Never delete or overwrite reserved files blindly. Upgrade refuses overlapping unresolved legacy records rather than discarding recovery evidence; resolve the reported conflict before retrying.

Application-state snapshots contain pending journals and processing records, **not source comics or staging/held files**. Restoring state does not rewind filesystem changes; retain matching state and filesystem backups. Resolve relevant pending operations before catalog removal or offline root relocation.

### Bulk organization and naming templates

Select up to **100 books across library pages**, then choose **Organize selected**. The controls are destination root, **Folder name template** (default `{Series} ({Year})`), and **File name template** (default `{FileName}`). Generate the preview and review every source, destination, hash and conflict, then choose the green **Move** button; no confirmation checkbox is required. Preview rows are read-only; adjust the templates to change names. Changing the destination or either template disables Move until a fresh, applicable preview is available.

For one-click archiving, choose **Move to Archived** beside **Organize selected**. It moves the selection to the configured Archived root using the default folder and filename templates above, without opening a window or asking for confirmation. The same preflight and revision checks run automatically; conflicts or a missing Archived root stop the action without falling back to another root. Progress, results and errors appear inline in the library. Sign out is blocked while Archive prepares or applies its batch; forced session expiry still clears authenticated state. After an interrupted or uncertain outcome, check current locations and use **Book details → Move / reorganize** for pending recovery; nothing is retried automatically.

Folder and filename tokens are `{Series}`, `{Year}`, `{Number}`, `{Title}`, `{Publisher}`, `{Volume}` and `{FileName}`. `{FileName}` is the current filename without its extension; the server appends the unchanged archive extension. Metadata tokens are sanitized as described above without modifying saved metadata: `BRZRKR: A Faceful of Bullets` becomes `BRZRKR_ A Faceful of Bullets`. Missing destination folders are created automatically. Missing metadata (including `{Year}`), malformed/unknown tokens, values that produce empty names and unsafe literal template paths are reported; automatic folder fallbacks do not make explicit missing tokens valid. Destinations that collide after sanitization are blocked before moving. Template and explicit bulk API previews return publisher-prefixed relative folders, which can be sent unchanged when applying the reviewed batch.

The server revalidates **the entire batch before its first move**. Existing destinations, collisions between selected books, path swaps/cycles and stale source/catalog data block application. Unchanged rows are skipped without journal entries; an entirely unchanged batch cannot be applied.

Execution is **sequential, not all-or-nothing**, using the same verified per-book move engine. The first execution failure stops the batch; earlier committed moves remain. Results distinguish completed, unchanged, failed and not-attempted books. A committed move awaiting journal cleanup can appear as both completed and failed. A lost response leaves the outcome unknown, never an automatic retry. Use the dialog's per-book pending-recovery buttons—even for unavailable books—and check each book's current location before generating another preview.

## Account management

- **Change password** requires your current password and a different new password of 12–256 characters. Success ends all your sessions; sign in again with the new password. Attempts are limited to five per minute per account.
- Entered password drafts warn before incidental navigation or closing/reloading; deliberate **Cancel** clears them. Password drafts are never stored. While a password change is pending, fields, Cancel, home navigation, and sign-out are locked; in-app navigation is guarded and closing/reloading warns about the pending request. A rejected request retains entered values.
- Administrators use **Manage accounts** to list/create accounts, change administrator/reader roles, reset another account's password and delete accounts. A reset ends the target's sessions immediately. Their next login shows only the mandatory password-change screen; library APIs remain blocked until they choose a different password. Administrators change their own password through **Change password**, not the reset control.
- Changing a role ends the affected account's sessions. Saving an unchanged role does not. Demoting or deleting the last administrator is rejected, including concurrent requests. An administrator can demote/delete their own account only when another administrator remains.
- Deleting an account permanently removes its progress, bookmarks, ratings, manual/smart lists, list folders, memberships and reader preferences. Shared comics, metadata, source files and other accounts' private data remain intact. Reusing a deleted username creates a new account without inherited history.
- A network/server failure after an account mutation is reported as an unknown outcome, not proof of rejection. The UI refreshes observable account details while keeping drafts and does not automatically repeat the mutation. A refreshed account list cannot confirm which password was set; inspect the warning before another action.

Sessions use the `PanelHaven.Session` cookie and are checked against the account database on every authenticated request. Password changes/resets, role changes and deletion invalidate existing cookies; all sessions from before the Panel Haven rename require a fresh sign-in. There is no email recovery or library-specific access control.

## Backup, restore and root relocation

These are operator commands, not browser endpoints. Stop the server for offline `--backup`, restore and relocation; `--backup-live` deliberately permits the running server. Offline operations hold an exclusive sibling `<DataPath>.state.lock`; live backups coordinate with maintenance using `<DataPath>.backup.lock`. Never delete lock files to bypass a running process. Use absolute paths and the same `DataPath` as the server. Source archives are never copied, moved or deleted by these commands.

```bash
# The backup's parent directory must already exist; destination must be new.
dotnet run --project web/PanelHaven.Web.csproj -- --DataPath /private/panelhaven-state --backup /private/backups/panelhaven-before-change

# Live snapshot using an already-built matching application; no server restart.
dotnet /absolute/app/PanelHaven.Web.dll --DataPath /private/panelhaven-state --backup-live /private/backups/panelhaven-live

# Restore into a new/empty state directory, never over an existing installation.
dotnet run --project web/PanelHaven.Web.csproj -- --DataPath /private/panelhaven-restored --restore /private/backups/panelhaven-before-change
```

Backups contain a consistent `panelhaven.sqlite` snapshot and the complete cookie-signing key directory, including revocations. Thumbnails regenerate and are excluded, as are transient SQLite sidecars and the process lock. Library paths, TLS configuration and comic files are external to the backup. Backup destinations and restored state are staged and published only after validation; existing destinations, overlaps, unsafe links, malformed key XML and invalid databases are rejected. Restore checks integrity and required schema, not the trustworthiness of an arbitrary third-party database: use only trusted backups from this app version.

Snapshot database/key files are flushed before publication; on Linux the key/staging directories and publication parent are flushed too. Linux maintenance rejects special files such as FIFOs before opening database, sidecar or key files. The scheduler flushes its completion marker and containing directories before pruning older snapshots; a flush failure prevents retention. Actual power-loss and non-Linux directory-durability guarantees still require platform-specific verification.

On Unix, created state/backup directories are private (`0700`) and persistent files are `0600`. Windows inherits parent-directory ACLs; secure those directories yourself. Backups contain password hashes and signing keys and are not encrypted by the application. Machine/certificate-encrypted keys, if configured externally, still require their original decryption material. Test a restored instance before replacing live state; point `DataPath` at it and supply your library/deployment configuration. Existing accounts and private reading data remain usable.

### Relocate library roots

For a root move, back up first and preview an exact relative-path mapping:

```bash
dotnet run --project web/PanelHaven.Web.csproj -- --DataPath /private/panelhaven-state --Libraries:0 /new/comics --relocate-from /old/comics --relocate-to /new/comics
# After reviewing MAPPED/SKIPPED/CONFLICT output:
dotnet run --project web/PanelHaven.Web.csproj -- --DataPath /private/panelhaven-state --Libraries:0 /new/comics --relocate-from /old/comics --relocate-to /new/comics --apply-relocation true
```

The destination must be a configured safe root. Each file is freshly validated and hashed; it must match the retained historical hash, or—when older catalogs have no hash—the old root must be an explicitly verified symlink to that exact destination root. The latter proves current path correspondence, not historical byte identity. Ordinary scans/readers still reject symlink roots and internal links. No filename-only or fuzzy matching occurs.

Resolve relevant pending file operations **before moving library files offline**; preview and apply refuse them before changing the catalog. Completed move history is not retained or remapped. Pass all remaining library roots in the command configuration too.

Relocation preserves the old book ID. An already-imported destination row must have a recorded content hash matching the file now at that path. If the hash is missing or differs, or private progress, ratings, bookmarks, list positions or edited metadata conflict, both rows are retained and reported. Successful merges also retain saved page order and explicit page-edit intent. Each book's changes are transactional, so a batch can apply safe pairs while leaving conflicts untouched. Review the final counts, not just the process exit code. Restart with the new roots after applying; committed imports are skipped on the next scan.

### Scheduled live backups (web-managed Linux user timer)

Under **Server settings → Scheduled backups**, enable daily backups and choose a destination, local `HH:mm` time and retention from 1–3650 successful snapshots. Defaults are **03:00** and **14** snapshots. Save with your current administrator password and check the displayed timer status. The app generates the owned `panelhaven-backup.service` and `.timer` units; do not install static templates or maintain a second scheduler.

Python 3.9+, Linux user systemd and a durable published application/runtime are required. The publish output includes `scripts/backup.py`, which reads the private managed settings file and rejects FIFO settings without blocking. A matching existing installation's original backup configuration is imported on initial setup; subsequent saves migrate its units. Its former `backup.env` and separately installed helper are no longer used after migration.

The backup root must be dedicated, outside state, Library, Archived, Unsorted, settings and application trees, owned by this user and mode `0700`; its parent must exist. Changes apply without restarting the application. Errors are reported without pretending the saved schedule is active; startup reapplies the saved schedule. Backup-timer errors do not disable independent application-service controls. Disabling backups stops/disables the timer without deleting snapshots.

For host-side diagnostics or an immediate run of the same job:

```bash
systemctl --user start panelhaven-backup.service
systemctl --user list-timers panelhaven-backup.timer
journalctl --user -u panelhaven-backup.service
```

`Persistent=true` catches a missed run when the user manager next becomes active; it does not wake a powered-off machine. Without lingering, the user manager generally runs only while logged in. Use the web settings for schedule changes; custom unit drop-ins are refused rather than silently overridden.

Each run takes an exclusive scheduler lock and invokes the validated `--backup-live` CLI. Busy maintenance, a changing key ring or any backup failure fails the job without pruning old backups. Only after success does retention remove excess marked `scheduled-*` containers with the exact expected snapshot layout; manual/unmarked directories and symlinks (including snapshots containing links) remain untouched. Failed/interrupted containers can remain unmarked for manual inspection, so retention is not a disk quota. Never add files to or repurpose scheduled containers. The newest successful run is always retained, even after a backward clock adjustment.

Restore a **trusted** scheduled backup using the existing offline command with `--restore /private/panelhaven-scheduled-backups/scheduled-.../snapshot` and a new/empty `DataPath`, not the outer marked container. Keep the original intact and test the restored instance before switching state. Snapshots contain password hashes and cookie-signing keys, **are not encrypted**, and exclude comicbooks, thumbnails and deployment settings; protect their storage and keep separate off-host copies as needed. The deterministic wrapper check is `python3 scripts/test_backup.py`.

### Upgrading an existing installation to Panel Haven

This is an offline rename of this web application's state, **not** an import of the ComicRack desktop database. There is no automatic migration or legacy-name fallback. Starting against an unmigrated state directory can create an empty `panelhaven.sqlite` instead of opening your existing library.

1. Stop the old server and disable service/container auto-restarts. Keep it stopped throughout migration.
2. Before replacing the old deployment, use its **old binary** to make a backup: `dotnet /path/to/old/ComicRack.Web.dll --DataPath /absolute/existing/state --backup /absolute/backups/before-panelhaven`. Use your actual paths and a new backup destination; retain the backup unchanged. This command validates database integrity with the application's required `NATURAL_NUMBER` collation; generic SQLite tooling cannot run that integrity check without registering the collation.
3. Confirm that `DataPath/comicrack.sqlite` exists and `DataPath/panelhaven.sqlite` does not. With no application or maintenance process running, open the existing database with SQLite tooling, run `PRAGMA wal_checkpoint(TRUNCATE);`, and require a successful, non-busy result (`0|0|0`), then close the SQLite connection. Do not proceed while `comicrack.sqlite-wal` or `comicrack.sqlite-shm` remains; investigate remaining connections/checkpoint failures rather than deleting a WAL that may contain committed data.
4. Rename only `DataPath/comicrack.sqlite` to `DataPath/panelhaven.sqlite`. Preserve permissions, the entire `keys/` directory (including revocations), thumbnails and all other state. Keep the same `DataPath`, library roots, local repository checkout path and Git remote.
5. Update deployment commands/project references to `web/PanelHaven.Web.csproj` or the published `PanelHaven.Web.dll`; the checks project is `web-checks/PanelHaven.Checks.csproj`. Replace any configured `COMICRACK_ADMIN_USERNAME` / `COMICRACK_ADMIN_PASSWORD` with `PANELHAVEN_ADMIN_USERNAME` / `PANELHAVEN_ADMIN_PASSWORD`; existing accounts still use their stored passwords, not bootstrap values. Update custom API clients to send `X-PanelHaven-Request: 1` for non-GET/HEAD API requests.
6. Start the renamed application using the same state directory and confirm the existing accounts, library and private reading data are present. **Every user must sign in again:** both the cookie name (`PanelHaven.Session`) and data-protection application identity (`PanelHaven.Web`) changed. Retaining the key ring does not make old cookies valid.

New backups require the `panelhaven.sqlite` basename. To restore a trusted pre-rename backup, work on an **offline copy** of that backup, rename its `comicrack.sqlite` to `panelhaven.sqlite`, and leave `keys/` unchanged before running the new restore command into a new/empty state directory. Old backups contain a consistent snapshot without WAL sidecars; do not substitute an uncheckpointed live database copy. Keep the original backup intact for rollback with the old binary. Old-name backups are not accepted directly.

## HTTPS and trusted proxies

Default local mode accepts only loopback clients and ignores forwarded headers. For remote access, set `Deployment__RequireHttps=true` and explicitly list allowed hostnames. HTTPS-required mode rejects insecure requests rather than redirecting credentials, uses `Secure` session cookies, validates Host and sends HSTS over HTTPS.

Direct TLS uses Kestrel's native certificate configuration:

```bash
export Deployment__RequireHttps=true
export Deployment__AllowedHosts__0=comics.example.com
export Kestrel__Certificates__Default__Path=/private/certificates/comics.pfx
# Supply Kestrel__Certificates__Default__Password through your secret/environment manager.
dotnet run --project web/PanelHaven.Web.csproj --urls https://0.0.0.0:5178
```

Replace the example hostname and certificate with your actual deployment values. No public DNS, certificate issuance or firewall changes are performed by this app.

Behind a TLS-terminating reverse proxy, use the same HTTPS requirement/host list, bind Kestrel HTTP to loopback or a private interface, and set `Deployment__KnownProxies__0` to the proxy's exact IP (additional proxies use indexed keys). The proxy must preserve the allowed Host, strip untrusted incoming forwarding headers and supply both `X-Forwarded-For` and `X-Forwarded-Proto` with matching counts. Only one hop from an explicitly trusted peer is processed, before authentication and IP-based rate limiting. `X-Forwarded-Host` is never trusted. Wildcard hostnames, proxy networks and implicit proxy trust are not supported; configuring proxies without HTTPS-required mode is rejected.

## Safety and operating limits

The test installation supports LAN HTTPS, but public deployment still requires trusted TLS, firewall rules, protected secrets and an operational security review. Web settings do not configure the firewall or issue certificates. All users share access to all books; library-specific permissions are not implemented.

The private state directory contains SQLite data and persistent cookie-signing keys. Keys are not encrypted at rest by the application; protect this directory with OS permissions and encrypted storage where needed. Keep it outside publicly served folders. Use the live/offline backup and offline restore commands above; do not copy only the live SQLite main file while WAL writes are active.

Non-GET/HEAD API requests require `X-PanelHaven-Request: 1`; the browser client supplies it. The session cookie is HTTP-only and SameSite Strict, with Secure enabled in HTTPS-required mode.

### Archive and filesystem boundaries

Archives are read without extraction. Requests have a 64 KiB body limit. Archive checks reject traversal names, symlink/reparse paths, duplicate entries, DTDs and unexpected XML roots. Limits: 1 GiB archive, 10,000 entries, 16 MiB ZIP central directory or RAR/7z headers, 32 MiB per page, 2 MiB per XML document, 2 GiB declared expanded size and 1000:1 expansion ratio. ZIP64, multipart and encrypted archives are unsupported. RAR5 and 7z decoder dictionaries are limited to 64 MiB; RAR4 PPMd has a format ceiling of 256 MiB. These are decoder limits, not a total process-memory guarantee. Unsupported 7z codecs, multi-input coder graphs and external header streams are rejected. Solid page access may replay earlier entries, so late pages can be slower. Raster signatures are checked when pages are served. Thumbnail decoding rejects sources above 32 million pixels before raster allocation and uses two fixed queues to allow at most two generations at a time; requests for the same book share a queue and reuse its completed cache file. Native decode calls are not interruptible mid-call.

Library directories must remain administrator-controlled: path checks are not a sandbox against a local attacker concurrently replacing filesystem entries. Symlinks in any path component, including root ancestors, are rejected during ordinary scans/reads. A changed archive requires rescanning before pages or thumbnails can be served. Missing/broken archives retain catalog history unless an administrator explicitly removes a confirmed missing entry. Moving files externally normally creates new identities; use the reviewed rename/move action, or eligible verified offline root relocation, to retain existing IDs and private data. Incremental scanning and cached duplicate hashes assume content changes also change size or modification time; unchanged archives are not rehashed on every scan.

### Scan lifecycle and diagnostics

Scan status and its completion revision are process-local, not a durable job queue. HTTP disconnects do not cancel a scan; server shutdown does. Startup automatically reconciles again and skips previously committed unchanged files. Progress reports discovered/attempted archives, not a speculative percentage. Error count is complete; the status summary retains only the first 100 messages. Cancellation is checked between traversal/import steps and archive/hash reads; filesystem or SQLite blocking operations may delay it.

**Detailed scan diagnostics:** administrators can choose **Export detailed scan log** in the hamburger menu, even after dismissing scan results. The JSON Lines (`.jsonl`) download contains UTC timestamps, scan IDs, per-file outcomes, validation stages, exception types/messages/details, and final scan counters/state. It includes logged errors beyond the summary's first 100, subject to retention. Successful later scans do not immediately erase earlier diagnostics. The administrator-only `GET /api/scan/log` endpoint downloads an independent snapshot with `private, no-store` caching; readers and anonymous users cannot access it.

Diagnostics persist in `DataPath/scan-log.jsonl` and `DataPath/scan-log.previous.jsonl`, each limited to 8 MiB. Rotation discards the oldest segment, so a busy library may retain only part of a scan; an interrupted scan may lack its end record. Text fields retain up to 16,384 characters plus an explicit truncation marker. Incomplete trailing records are omitted from exports and removed before appending after restart. These files are private diagnostics, not an audit trail or durable job queue. Log I/O failures leave scanning operational and display a warning; export failures allow retry. **Exports contain server paths and exception details: review before sharing.** Errors from before this feature was installed cannot be reconstructed; run a new scan to capture their current cause.

Reader page and thumbnail requests propagate cancellation into archive reads, unlike background scans. Cancellation is checked between bounded reads; a blocking filesystem or decoder call can still delay it.

### Pagination, caching and native dependencies

Library responses are SQL-paginated with a maximum of 100 books per API request; totals and each page share a read snapshot. Sorting uses a stable ID tie-break. Separate page requests can reflect concurrent library edits. Search/count queries still scale with catalog size; SQLite search case folding is primarily ASCII. Publisher filtering is exact. Thumbnail cache files may be deleted while the server is stopped to reclaim disk space; they regenerate on demand.

The native SQLite bundle is explicitly updated beyond the provider's default dependency to avoid [GHSA-2m69-gcr7-jv3q](https://github.com/advisories/GHSA-2m69-gcr7-jv3q).
Thumbnail generation uses MIT-licensed SkiaSharp with Windows and Linux native assets because .NET has no supported cross-platform raster-resize API. Preserve the packages' native third-party notices when distributing.
RAR/7z/TAR decoding uses MIT-licensed SharpCompress because .NET has no built-in RAR or 7z reader. No external archive executable is needed at runtime. Retained format fixtures contain original synthetic data; generation commands are recorded in `web-checks/ArchiveChecks.cs`.


## Development

See the README for [repository layout and build commands](../README.md#development) and [checks](../README.md#checks).

### Checks

#### Browser workflows

Browser-console checks: `web-checks/settings-page-check.js` covers route/focus/draft behavior; `web-checks/forms-check.js` covers metadata field preservation and filtering, live custom-field labels, row-removal focus, contextual account actions, manual-list readiness, and account draft guards. Run on an idle library page as an administrator; the forms check needs at least one book and another account. Neither check saves forms or changes server data.

`web-checks/account-check.js` checks pending password navigation/unload guards, stale-session completion, and uncertain account-mutation reconciliation with retained drafts. Run on an idle Library page as an administrator; it uses synthetic accounts and intercepted writes in an isolated application frame without changing saved data.

#### Feature-specific browser checks

`web-checks/metadata-matching-check.js` checks both named Match buttons, independent credential availability, candidate-provider retention, ranked matching, search cancellation/provider failure, real stale-preview rejection, guarded acceptance and preservation of missing fields, custom values and private progress. Run only on a disposable server with Book details open and `window.panelHavenMetadataMatchingCheck = { disposable: true, bookId: "fixture-id" }`. Provider responses are simulated; hints, metadata previews and saves use the real application. The check changes fixture metadata, not source files. Real processing checks (`intake-check.js` and `intake-queue-check.js`) require an explicit `provider: "metron"` or `provider: "comicvine"` in their fixture configuration and matching provider issue/volume IDs.

`web-checks/scan-log-check.js` exercises real diagnostic downloads, export-error recovery, and availability after dismissing scan results. Run in the browser console as an administrator after a completed scan containing an invalid comicbook, preferably in a disposable library. It does not change source files or server data. Console checks also cover detailed errors beyond the summary limit, cancellation/fatal records, bounded rotation, restart retention, partial-write recovery, private-file safeguards, and independent snapshot cleanup.

`web-checks/kavita-import-check.js` performs real read-status imports and must run only on a disposable server. Upload the fixture ZIP through the import dialog, then set `window.panelHavenKavitaImportCheck` with `disposable: true`, `sourceUserId`, `readyBookId`, `alreadyReadBookId`, `untouchedBookId`, and the six expected preview counts shown at the top of the script. The fixture needs multiple Kavita users and an unread multi-page comicbook. It covers source selection, invalidation, filtering/pagination, guarded reader transitions, existing-progress preservation, and re-preview after a lost success response. Error responses and the large pagination response are injected; matching and imports use the actual API. Console checks cover ZIP/SQLite bounds, conservative matching, account isolation, idempotence, stale atomic refusal and temporary cleanup.

Kavita verification used the supplied v0.9.1.4 backup: 11,360 completed files and 34 partial chapters, with actual read imports into synthetic comicbooks on a disposable instance. Chromium layouts were checked at 320, 390, 768, 1365 and 1920px, including dialog overflow, keyboard focus restoration and touch targets. HTTP checks covered anonymous/reader denial, malformed and oversized uploads, real stale-preview rejection, cross-account isolation and repeat imports. Original backup/comicbook hashes and existing completed progress were unchanged. Live account progress was not imported automatically.

`web-checks/cbz-replacement-check.js` performs a **real source replacement**, so run it only on a disposable server/fixture. Open Book details for a fresh supported non-ZIP source without a destination collision, then set `window.panelHavenCbzReplacementCheck` with `disposable: true` and its `bookId` before running the script. It checks review/cancellation/invalidation, refusal before replacement, nested focus, conversion with a deliberately lost response, persisted-status reconciliation, and retained metadata/private state/page order. Console checks cover real RAR/7z/TAR formats, collision/stale/security refusal, interrupted recovery, and relocation of conversion history.

`web-checks/ui-audit-check.js` exercises visible focus, group-preserving sorting, loading/error recovery, metadata filtering, move/menu dialog focus, reader image reuse, unload protection for account/move/organization drafts and pending work, move permissions/preview invalidation, failed-image spread retry/navigation, and scan dismissal across reloads and denied storage. Run on an idle Library page as an administrator with a configured move root and a readable series whose first selected comicbook has at least four pages. The check loads real application documents, intercepts tested writes, and does not save forms or server data. Reload afterward to discard local-only display preferences. For cleanup-failure verification, change its final invocation from `false` to `true` in the console copy; it should throw `Injected UI audit cleanup failure` while restoring the original `window.fetch` and `window.confirm`.

`web-checks/audit-fixes-check.js` checks discovery-context restoration, direct Details access during selection, dialog focus return, and dismissal of a pending read-only comparison. Run on an idle administrator Library page with a comicbook. By default it reads catalog data and intercepts comparison reads without changing saved data. To also verify Archive sign-out protection, use a disposable server with an Archived root and set `window.panelHavenArchiveCheck = { disposable: true, bookId: "fixture-id" }`. This optional check really moves that Library fixture into Archived while holding its response; it verifies that sign-out is blocked and the outcome remains visible.

`web-checks/selection-check.js` checks selection toggling and direct reader navigation. Its optional held-response regressions require a disposable server and `window.panelHavenSelectionCheck = { disposable: true, bookIds: ["A", "B"], listId: "manual-list-id" }`, with both readable fixtures visible on the current page and already in that manual list. It performs real membership and ordering changes and deletes the list, checking that newer selections survive each completion. Run it before the optional Archive check.

`web-checks/series-list-check.js` checks the smart-only picker, new smart-list draft and preview, cancellation, and selection/focus preservation from an opened named series stack. Its optional real-write checks require a disposable server and `window.panelHavenSeriesListCheck = { disposable: true, listId: "smart-list-id", scope: { series: "Exact series", publisher: null }, bookIds: ["expected-library-match-ids"] }`. Use a smart list that does not already include the series, with 1–100 expected Library matches after addition, including its prior matches. Set `publisher` to the scoped publisher (including an empty string for none), or `null` for all publishers. The check verifies preservation of existing matches and publisher scope, pending guards, a simulated lost successful response, and explicit retry without duplicated or changed rules.

`web-checks/library-navigation-check.js` covers stack/settings/reader return focus, browser Back/Forward with distinct arrangement settings, background focus preservation, and manual-list reorder focus including missing-result fallbacks. Run on an idle unfiltered Library page as an administrator with `window.panelHavenLibraryNavigationCheck = { disposable: true }`, a readable comicbook, a named series, and a manual list containing 2–96 Library comicbooks. Reader-progress and list-order writes are intercepted; reload afterward to discard simulated state.

`web-checks/browse-layout-check.js` reads real API results and exercises independent grouping/stacking/arrangement, exact publisher-and-series drilldown, natural minimum/maximum stack ordering, filtered counts, both paging directions, collapse/refresh, and browser Back/Forward focus. Use an isolated Library with at most 96 comicbooks, more than 24 publisher/series stacks, and shared series under two publishers on the first page. The verified fixture contains 60 comicbooks: two publishers with 15 series each (five shared), two numbered issues per stack. Separate top-level Chromium checks verified real catalog/stack/reader reloads, keyboard disclosures, grouped selection, empty states, and layouts from 320px to 1920px. Application anti-framing protections remain enabled.

`web-checks/advanced-filters-check.js` exercises real apply/clear, nested rules, stack drilldown, browser history and smart-list saving, plus simulated schema/preview/save failures and draft recovery. Run on an idle authenticated Library root with 1–96 disposable comicbooks and `window.panelHavenAdvancedFilterDisposable = true`. It creates a uniquely named smart list in that disposable account; it does not edit comicbooks. Reload between browser-check scripts to discard their simulated state.

#### Additional regression coverage

Audit-remediation regressions cover namespace-colliding XML scalars during import/migration, unchanged legacy bookmarks, corrupt thumbnail caches, special maintenance files, backup flush failures before retention, and separate service/timer status. The browser checks also cover maintenance navigation with excluding advanced rules and simulated active-reader write/move invalidation. `ui-audit-check.js` observes the displayed physical page rather than assuming page zero.

Settings checks also cover escaped JSON expansion, rejected-save preservation and reload at the 128 KiB boundary. Thumbnail checks cover equal-size/equal-timestamp replacements detected by saved page order and reconciled by rescan. Browser checks retain bookmark input identity, focus, caret and drafts; reject obsolete cover errors; guard account navigation during deletion; and exercise private bookmark/preference failure, blocked departure, retry and stale-session completion using intercepted writes. List/folder form validation retains actionable errors without changing status codes or response structure. Exact-series aggregate filters use an additional case-sensitive index without changing their matching rules. List checks verify that case-only series differences cannot fill another series' missing issues or change its reading status.

### Verification limits

Use disposable libraries for mutation checks. Chromium emulation does not verify physical touch devices, screen readers, full browser zoom, or other browsers. Linux checks do not cover Windows file sharing and replacement. Local recovery checks do not establish durability during NFS server power loss or cover every NFSv4 ACL policy. Provider fixtures verify request and response handling, not live credentials, quotas, or availability.

A previous recently-added-list check intermittently encountered SQLite Error 5 during connection-pool reclamation. A later passing run did not establish its cause.

## Full-port parity inventory

This inventory is based on the upstream engine, database, provider, display and dialog source. It is a roadmap, not a claim that the missing functionality exists.

| Area | Current implementation | Remaining for full port |
| --- | --- | --- |
| Embedded metadata | ComicInfo/ComicBook metadata import | Legacy desktop database and list import explicitly excluded |
| Archive/image support | CBZ/ZIP, CBR/RAR4/RAR5, CB7/7z, CBT/TAR with PNG/JPEG/GIF/WebP | DjVu, web comics, additional image codecs and large/ZIP64 archives; PDF excluded by request |
| Library organization | Paginated grid, independent series/publisher/folder sections and stacks, arrangement within sections, filtered series reading statistics, search/filters, cached thumbnails, watched folders, missing/unavailable tracking, exact-duplicate reports with read-only comparison and explicit missing-entry removal | Further metadata grouping/stacking fields, collection organization, and safe duplicate-resolution actions |
| Reader | Single/continuous/spread modes, zoom/pan/fullscreen, RTL/touch, visual adjustments, personal/embedded bookmarks, editable page types, shared non-destructive page order and saved preferences/progress | Further desktop parity, image editing and physical archive page insertion/removal |
| Metadata | 42 scalar fields, custom values, validation, stale-safe previews, page-type/bookmark editing, ranked Metron or Comic Vine matching, JSON/CSV export, explicit CBZ/ZIP write-back, and non-ZIP-to-CBZ replacement with saved metadata | Further page-structure editing and direct write-back in original non-ZIP formats |
| Lists | Private manual lists, ordering, nested folders and bounded nested AND/OR smart rules, matching previews and additional metadata fields | Further metadata/custom-field coverage; no legacy list import |
| File management | Reviewed Linux single/bulk rename/move with metadata templates, same-mount ACL preservation, no-overwrite NFS fallback and durable pending recovery without completed history or Undo; reviewed permanent selected-file deletion with stale checks and partial results; journal-aware offline root relocation; atomic CBZ/ZIP metadata replacement; verified download-only single/batch CBZ conversion; same-folder CBZ source replacement with interrupted-operation recovery | Cross-mount ACL/xattr transfer, additional output formats and file-operation support beyond Linux |
| Automation | Automatic folder watching and startup/periodic scan reconciliation | Bulk metadata matching, automation rules and persistent background jobs; no legacy plugin-runtime requirement |
| Accounts/operations | Admin/reader roles; account lifecycle and private data; web-managed server configuration and secrets; verified whole-state data relocation; Linux user-service startup/restart; state backups/restore and web-managed backup timer; HTTPS-required mode and explicit proxy/host trust | Self-service recovery, library permissions, public-deployment review and encrypted/off-host automation |

Legacy ComicRack database/list migration and PDF support are out of scope by request; embedded comic metadata support remains. Both recommended reader batches are implemented, including rotation/color adjustment, bookmarks and embedded page-type handling. No legacy plugin or Android-client protocol compatibility is required.

## Source provenance

Panel Haven references [maforget/ComicRackCE](https://github.com/maforget/ComicRackCE), whose [README](https://github.com/maforget/ComicRackCE/blob/master/README.md) describes its decompiled origins and whose [license file](https://github.com/maforget/ComicRackCE/blob/master/LICENSE.txt) contains GPL-2.0 terms. The reference checkout is not included here; this application does not load its Windows assemblies or native DLLs.

See [License and attribution](../README.md#license-and-attribution) for the project's unresolved licensing status and dependency-notice requirements.

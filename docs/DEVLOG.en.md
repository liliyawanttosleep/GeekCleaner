# GeekCleaner — Development Log

[中文版](DEVLOG.zh-CN.md) · Keep both files in sync: every change gets the same entry in each.

Last updated: 2026-12-05 · Version: 0.7

---

## 1. What this is

A Windows desktop tool, modelled on Geek Uninstaller, that (a) lists all installed programs, explains what each one does and how important it is, and removes programs together with their registry entries and leftover files; (b) identifies junk files and recommends what to clean; (c) analyses what occupies one or more disks and recommends cleanups; (d) manages startup items; (e) sets the default program for common file formats and links. One x64 WinForms executable, built with the C# 5 compiler that ships with Windows. UI in Simplified Chinese, dark theme, custom-drawn controls.

## 2. Current features

### Applications page
- Sources: uninstall registry keys (HKLM 64-bit, HKLM `WOW6432Node`, HKCU), unregistered program folders (Program Files, `%LocalAppData%\Programs`, drive roots, `Games`, `SteamLibrary\steamapps\common`, … on every fixed drive), and Store apps via `Get-AppxPackage`.
- Vendor folders with no top-level exe (e.g. `Tencent`, `EA`) are expanded into their sub-programs.
- **Columns: name, main function, developer, size, install date, last used, importance.** Click a header to sort.
- **Detail card** at the bottom for the selected program: main function, developer / version / type, size / install date / last used, install location with its source ("from the Steam app manifest", "inferred from the uninstaller location"), importance with its reason, and advice.
- **Function and importance** (`src/Knowledge.cs`): about 100 rules matched on name / publisher / main exe give a category (e.g. graphics driver, dev tool, game platform) and a one-line description; otherwise the exe's file description is used. Four importance levels: **core, do not remove** (drivers, runtimes, system components, a game platform that hosts games), **important** (used in the last 30 days, or a commonly needed kind such as browsers, office, dev tools), **normal**, **removable** (large and unused for a long time).
- **Details are filled in the background**: exe description, company and version (`FileVersionInfo`); last used = newer of UserAssist and Prefetch (`C:\Windows\Prefetch`, admin only); Steam games' size, install time and last played come from `appmanifest_<id>.acf`.
- Search (name, function, developer); filter chips: all / desktop / portable / Store / games / removable.
- Multi-select (Ctrl/Shift) for batch uninstall or force delete; the confirmation warns separately about core programs and Steam games.
- Uninstall flow: run the program's uninstaller (MSI via `msiexec /x`) → wait for the user to confirm it finished → scan leftovers → show the list → process what the user leaves ticked.
- Store apps are removed with `Remove-AppxPackage`. Other actions: modify/repair, open install folder, jump to the registry key, remove only the list entry, web search, `winget` update.
- **Quarantine** button: browse, restore or permanently delete items moved away earlier.

### Leftover scan (`LeftoverScanner`) and deletion safety (rewritten in 0.6)
- Search terms: cleaned display name, install folder name, uninstall key name (not `Steam App 123` or GUIDs); publisher handled separately; a blacklist of generic words.
- **The install directory comes only from trusted sources**: registry `InstallLocation`; for Steam games only `steamapps\common\<installdir>` from the `appmanifest`; an inferred directory (icon or uninstaller location) must resemble the program name (`Guard.NameLike`) and must not come from a platform-hosted uninstall (`steam://`, `msiexec`, …, see `Guard.IsHostedUninstall`). Inferred directories shared by several programs or containing other programs are dropped.
- **Protected locations** (`Guard.LauncherRoots` plus `Util.IsSafePath`): drive roots, Windows, Program Files, the user profile and their parents; every Steam library (from the registry and `libraryfolders.vdf`) with its `steamapps`, `common`, `workshop`, `userdata`, `config`; Epic, WeGame, Ubisoft, GOG folders; the quarantine and backup folders. `Guard.CheckWholeDir` refuses to remove any of these whole, any directory containing them, and any directory containing another program; refused paths are listed at the top of the leftover dialog as "excluded automatically".
- **When the install directory is not trusted**, registry values, services, firewall rules, tasks and shortcuts are not matched by path (that step deleted the values in the Steam and WallpaperEngine keys during the incident).
- Folders ≥ 20 GB, or ≥ 2 GB with a name unlike the program, or an inferred install directory, are marked "please confirm" and unticked by default. The confirmation lists folders with sizes and adds a warning above 50 GB.
- Registry: parallel walk of `HKCU\Software` and `HKLM\SOFTWARE`, same matching as 0.5; exported to `Backups\*.reg` before deletion.
- **Files and folders are no longer deleted outright; they are moved to a same-volume quarantine** `X:\GeekCleaner.Quarantine\<time>_<name>\` (a rename, instant), with `manifest.txt` (number → original path) and `info.txt` (label, time, matching `.reg` backup). Kept 7 days and purged at startup after that; until then the Quarantine window restores a batch (optionally importing the registry backup) or deletes it permanently. Items that cannot be moved (cross-volume, locked) fall back to the 0.5 force delete only if ≤ 2 GB; larger ones are kept and reported.
- Since 0.8 items that cannot be moved are no longer deleted: they are moved piece by piece and locked files go to quarantine at reboot.
- Stubborn-file handling (take ownership, ACL reset, watchdog kill, service stop) unchanged from 0.5, see `src/Force.cs`.

### Thorough removal (0.8, `Traces.cs` + `Remove.cs`)
- **Tracing** (`Tracer`): reads every autostart location (Run keys, services and their `ServiceDll`, drivers, scheduled tasks including the `Microsoft` folder, IFEO, Winlogon, WMI) and running processes, and scores each file on evidence: same company, its path written inside the program's files, started by it, installed at the same moment, matching name or initials, unsigned file in the Windows directory. 3 points = belongs to it; 2 points = listed but unticked. Every item states why.
- An inferred main directory is trusted only if the name matches, the main exe's company equals the publisher and no other program lives inside; otherwise the 0.6 rule (no path matching) still applies.
- Excluded: files of other installed programs, signed files in the Windows directory, Store apps. More than 8 external components demotes them all to "please confirm". Only "what it started" counts, never "what started it".
- **System changes**: browser policies and home page, URLs appended to browser shortcuts, system proxy, hosts, root certificates, firewall, COM registrations (the whole CLSID), context menus, file types, other signed-in users' registry, usage records. Only provable changes are handled; an ownerless local proxy and policies on managed PCs start unticked.
- **Flow** (`Remover.Delete`): back everything up to disk → stop services and processes → remove → rescan → "clean" or "N left, and why". An item whose backup fails is not deleted; cancelling before removal starts leaves no change. Locked files are **moved to quarantine at reboot**, and the first launch after the reboot re-checks.
- Backups live in the quarantine batch under `_meta\` (`.reg`, task XML, original hosts and shortcuts, certificates, WMI MOF): restored together, expired or erased together.
- Services hosted by system processes such as `svchost` are disabled, not killed; they go away after a reboot.
- Before removing a game platform the games it manages are listed and confirmed separately. Folders with personal data (notes, saves, documents) start unticked.

### Junk page
- Targeted categories (system drive): temp files, Windows Update cache, Delivery Optimization, error reports and dumps, thumbnail cache, browser caches, **GPU shader caches**, Windows logs, dev-tool caches, old installers in Downloads, old Windows installation, Recycle Bin.
- Full-drive walk finds temp files, crash dumps, partial downloads, old logs, `.bak`/`.old`, files ≥ 1 GB.
- **Location-aware**: normal / program or game folder / personal folders (Documents, Desktop, Pictures, …) / code repository (a directory with `.git`). Large files and logs inside program and game folders are not listed; `.log`/`.bak` inside repositories are reference only; `node_modules`, `.venv`, `site-packages` and the quarantine are skipped; virtual disk images are always "your call".
- **Every item has a "reason" column** explaining why it is listed (e.g. "old log, not modified for 193 days", "large file, 13 days unmodified, inside a code project").
- Scoring and the four levels as in 0.4 (importance 50 + idle 30 + size 20; risk 3 capped at "your call", risk 2 at "can clean"). One-click buttons never tick "your call".
- Cleaning: risk 0–1 caches are deleted; risk ≥ 2 items (backups, old installers, large files, …) go to quarantine and can be restored for 7 days, and **are skipped, never deleted, if they cannot be quarantined** (0.8); the Recycle Bin starts unticked (0.8); `Windows.old` is the exception (too large; deleted directly, stated in the confirmation).

### Disk analysis page
- **Several disks can be selected** and are analysed together; results are merged (donut centre shows "N disks").
- Donut by file category, summary cards, file-age distribution; right-hand list has four modes: **cleanup suggestions**, folders (two levels), largest files, file types.
- **Suggestions after analysis** (`Advisor.Build`) in four safety levels: safe / recommended / confirm first / reference only. Sources: the junk categories found by a junk scan of the same disks, large long-unused "removable" programs, old installers (≥ 90 days) and old archives (≥ 1 year, ≥ 500 MB) outside program areas, low free space, the hibernation file. Double-clicking a suggestion acts on it (ticks the category on the junk page, selects the program on the apps page, or reveals the file); "go clean" ticks the safe and recommended levels.

### Startup page (0.7)
- Sources: the `Run` keys of `HKCU`, `HKLM` and `HKLM WOW6432Node`; the current-user and all-users Startup folders (`.lnk` targets resolved); scheduled tasks with a logon or boot trigger (XML under `System32\Tasks`, `Microsoft` folder excluded); Store app startup tasks (`AppModel\SystemAppData\<family>\<task>\State`).
- **Startup items are pinned at the top**: the first group "开机启动项" lists every item (running ones first, disabled ones after); the second group "其他程序" lists the other desktop programs on the machine, and **ticking one adds it to startup** (an `HKCU\...\Run` value, recorded in `HKCU\Software\GeekCleaner\AddedStartup`); unticking removes it again.
- Columns: name, state, main function, publisher, source, advice. Function and publisher come from the apps-page rule table or the exe's version info. Drivers, security, input and sync components are marked "keep" and disabling them asks for confirmation.
- **Enable/disable uses the same mechanism as Task Manager**: `Run` keys and Startup folders get a `StartupApproved` binary value (first byte 02 enabled, 03 disabled, plus a timestamp), leaving the original entry untouched so it can be ticked back; scheduled tasks use `schtasks /Change /ENABLE|/DISABLE`; Store tasks change `State` (2 enabled, 1 disabled by user; 3 and 4 are policy-locked and left alone).
- Items whose target no longer exists are marked "invalid"; "删除失效项" exports the registry value to `Backups\*.reg` and moves `.lnk` files to quarantine before removing them.
- `ExeOf` looks through `rundll32`, `cmd /c`, `explorer`, `wscript` and similar hosts to find the program actually started.

### Default apps page (0.7)
- Left: common formats in groups: web browser (http, https, .html, .htm), e-mail (mailto), PDF, spreadsheets, documents, presentations, plain text and code, images, video, audio, archives, e-books; 51 in total, each showing which program opens it now (`AssocQueryString`). Clicking a group header selects the whole group.
- Right: programs that can open the selected formats: registered ones (`RegisteredApplications` Capabilities, `OpenWithProgids`, `OpenWithList`, `Applications\*\SupportedTypes`), installed programs recognised from a per-group list (7-Zip, WinRAR, Bandizip, PotPlayer, VLC, …), and "其他程序…" to pick any exe. Several ProgIds of the same shell program (Explorer) are merged into one row. "n/m" shows how many of the selected formats it handles.
- **Setting a default (applies to the whole Windows account)**:
  1. The program's own ProgId for that format (e.g. `7-Zip.7z`) is preferred; otherwise GeekCleaner creates `HKCU\Software\Classes\GeekCleaner.Open.<exe>` (`"exe" "%1"`, icon, name) and adds it to the format's `OpenWithProgids`. The previous program is logged in `Backups\default-apps.log`, which "恢复上一次" uses to switch back.
  2. If the program has no registered-application entry, GeekCleaner registers Capabilities for it as `GeekCleaner.Open.<exe>` (listing only the formats chosen for it), so Windows Settings has a default-apps page for it.
  3. Right after registering, it checks which program Windows actually uses. If the format had no user choice and no other candidate, the registration takes effect immediately.
  4. Everything else (an existing user choice, several candidates, URL protocols, the UCPD-protected http / https / .pdf) **is confirmed in Windows**: GeekCleaner opens that program's default-apps page in Windows Settings, the user clicks "Set default" or picks it per format, then clicks OK in GeekCleaner, which checks again and reports exactly which formats changed.
- **User choices are never forged or deleted**: `UserChoice` / `UserChoiceLatest` in Windows 10/11 carry a hash so that software cannot silently change defaults; this machine (build 26300) uses `UserChoiceLatest`, whose algorithm is new, and ignores a legacy `UserChoice`. GeekCleaner does not compute or write these hashes, does not delete the user's existing choice (that would turn the format into "ask every time"), and does not bypass UCPD.
- Example: select the archive group and 7-Zip → .zip / .7z / .rar etc. open in 7-Zip on double-click; for encrypted archives 7-Zip shows its own password prompt (7-Zip's behaviour).

### Shell
- Dark theme, sidebar with free-space bars, busy indicator, cancellable long operations.
- Icon generated from vector code (`Logo.Draw`). Manifest: `requireAdministrator`, DPI-aware, long paths.

## 3. Architecture

File list in [AGENTS.md](../AGENTS.md). Key points:

- Scanners run on `Task.Run`, report through `Action<string>`, honour a `CancellationToken`.
- While busy, `MainForm.isBusy` blocks all actions and action buttons are disabled individually.
- `DarkList` is a custom-drawn `ListView` (virtual mode for big lists). Check state lives in the data objects.
- Deletion safety has three layers: **locating** (`AppScanner.ResolveSteam`, the safe `GuessLocation`, `ValidateGuesses`) → **exclusion during the scan** (`Guard.CheckWholeDir`, the `instSure` switch) → **re-check before deletion and move to quarantine** (`LeftoverScanner.Delete`, `Quarantine.Session`). Run `--selftest` after touching any of them.
- `AppEntry` details (`Enrich`, `Knowledge.Classify`) are filled in the background after the list appears; `DetailsLoaded` marks completion.

## 4. Verification status

Keep this section honest when you update it.

**Actually run (read-only, or only on test folders):**
- `GeekCleaner.exe --selftest` (non-elevated build, 2026-12-05): all pass. Covers path boundaries, protected folders, hosted-uninstall detection and name similarity; found the 2 Steam libraries on the dev machine and confirmed they cannot be removed whole; enumerated 267 programs, none of which has a platform folder (or its parent) as install directory; all 15 inferred directories resemble their program names; **replayed the incident via reflection**: "樱姬" (Steam App 1732740, game files gone) no longer gets an install directory, and a scan forced to use `E:\steam` as install directory lists no platform folders and no registry values; a real Steam game's (Stellar Blade) leftovers contain only its own `steamapps\common\StellarBlade`; the D: junk scan (4.7 s) lists nothing inside `.git`, no large files in game libraries, and every item has a reason; the quarantine completed move → list → restore → purge on test files in `tools\out`.
- Only 4 of 267 programs end up as "other / purpose not identified".
- Screenshot mode (`--shot`) checked the apps page (with a Steam game's detail card), the junk page, and the disk page's suggestions and folders; no overlapping controls.
- **Startup and default apps (2026-12-05)**: `--selftest` gained read-only checks (startup scan, `ExeOf` parsing, current and candidate programs for all 51 formats, candidates found for archives and video): all pass. `--assoctest` writes to the registry and is **run outside the Claude app by a one-off scheduled task `GeekCleanerAssocTest`** (the app is MSIX, so `HKCU` writes from the session are redirected); it only uses the test extension `.gcassoctest` and a test startup value and removes everything afterwards: registration takes effect directly, the old program is logged, the new program appears under registered applications, several candidates correctly return "needs confirmation"; **with the `dialog` argument it opens the Settings page, and the development agent used screen control to pick Character Map in Windows' own "choose default app" window, after which the program confirmed the change**; startup scan, disable (original value kept), enable, add and remove all pass. Result: ALL PASS.
- Screenshot mode adds `startup.png` and `assoc.png`; layouts checked.


- **0.8 thorough removal (2026-12-31)**: in an isolated simulated PC (writes denied by default, private registry hive) with a harmless fake rogue: two processes restarting each other, 3 services (including an `svchost` DLL and a driver), 2 tasks, a CLSID, a context menu, a Task Manager hijack, browser policies, a shortcut URL, a proxy, hosts. The default selection removes 23 / 24 items (the proxy cannot be attributed); with everything ticked the rescan finds 0; restore brings back 24 / 24. Backup failure, cancel before start, cancel midway, running the program's own uninstaller first, and permanent erase behave as designed; 29 important files and the same company's legitimate program are unchanged.
- Read-only tracing of 126 real programs on the development PC: no component wrongly attributed, 6 "possibly related", all unticked. `--selftest`: ALL PASS. One leftover scan went from 104 s to about 17 s (desktop two levels deep, bulk registry reads, parallel large branches).

**Not executed by the development agent:**
- In 0.8: real service / driver deletion, removing and restoring root certificates and WMI entries, other users' registry, moving files at reboot and the re-check afterwards.
- Any real uninstall, leftover deletion or registry deletion, and quarantine/restore on real leftovers (quarantine logic only ran on test folders).
- The elevated exe itself (same source as the tested build), so **Prefetch reading is unverified** (0 records when not elevated).
- Actual junk cleaning and quarantining; restoring the registry with `reg import`.
- Disk analysis with several disks selected: the code path (`DiskStats.Combine`) compiles, but screenshots and the self-test only used D:.
- The 0.5 force-delete logic is still unverified on real stubborn targets.
- No real format (.zip, .mp4, …) was changed; the 7-Zip password prompt for encrypted archives is 7-Zip's own behaviour and was not tested.
- Startup changes that need admin rights (`HKLM`, all-users Startup folder, scheduled tasks) were not executed; only `HKCU` test values were.


## 5. Known limitations

- "Last used" comes from UserAssist and Prefetch (admin only); "no record" does not mean never used.
- Function descriptions come from a rule table; new or niche programs show their exe description or "purpose not identified".
- A Steam game whose files are gone (only the uninstall entry remains) shows no install location; uninstalling is left to Steam.
- Inferred install locations are labelled with their source; inferences that do not resemble the program name are discarded, so a few programs show no location.
- Junk idle time uses the newer of modified and accessed time, which errs on the conservative side.
- The quarantine occupies space on the original disk until purged after 7 days; purge it from the Quarantine window if space is needed now.
- Confirmation and result dialogs are still the light system `MessageBox`.
- Default apps apply to the current Windows account. Except for formats with no user choice and no other candidate, the user has to confirm once on the Windows Settings page; Windows 10/11 requires this.
- The Settings page differs between Windows versions; some have no "Set default" button at the top, so formats must be picked one by one.


## 6. Possible next steps

Not commitments; pick as needed.

- Dry-run mode writing a report instead of acting.
- Proper names and icons for Store apps; more function rules.
- Dark confirmation dialogs; English UI.
- Duplicate files, empty folders; filter by clicking a donut slice; folder drill-down.
- CSV export; startup-time impact of each startup item.

## 7. Changelog

### 0.8 — Thorough removal, fixes after ten testers (in progress, 2026-12-31)
- New `src/Traces.cs` and `src/Remove.cs`, see "Thorough removal". Deletion moved from `LeftoverScanner` to `Remover`.
- Ten testers who only saw the UI scored 0.7: weighted median 66.6 / 100, thorough removal lowest (45). Fixed as a result:
  - Junk cleaning deleted permanently when quarantining failed → now skipped; "old Windows installation" wrongly promised recovery → now says it cannot be restored.
  - Services and tasks were deleted without a backup → now backed up and restorable; a failed backup did not stop deletion → now it does.
  - Lists stayed blank after switching category while scrolled down → `DarkList.SetCount` scrolls to the top first.
  - The quarantine window's Close button was covered; the clean confirmation did not say what is unrecoverable or name files.
- Caught by testing during development: counting "the process that started it" as evidence walked up through terminals and editors to dozens of unrelated programs (blocked by the sandbox). Now only processes it started count, with a cap.

### 0.7 — Startup manager, default apps (2026-12-05)
- New `src/Startup.cs` (`StartupManager`) and the 开机启动 page: startup items pinned on top, other programs added by ticking; enable/disable via Task Manager's `StartupApproved` mechanism; scheduled tasks and Store startup tasks; invalid items removed after backup.
- New `src/Assoc.cs` (`Assoc`) and the 默认应用 page: 51 common formats in 12 groups, programs that can open the selection, set default, other program, undo, Windows Settings. Only registrations Windows allows; when confirmation is needed, the program's default-apps page in Windows Settings is opened and the result checked afterwards. No forged `UserChoice` hashes, no deleting of existing choices, no UCPD bypass.
- New `src/Pages2.cs` (partial `MainForm` holding the two new pages); `DarkList` supports group header rows.
- `--assoctest [dialog]`: real writes on a test extension and a test startup value; must run outside the Claude app (see AGENTS.md).
- Fixes: Store app publishers no longer show the signing ID (read `PublisherDisplayName` from `AppxManifest.xml`), and names are no longer just `App`; 15 regex `\b` in `Knowledge.cs` had been written as backspace characters by an earlier script, which disabled rules such as `alas`, `rtss` and `tgp`; restored. `tgp` no longer matches ChatGPT as a game platform, and `charles` no longer matches TranslucentTB's author as a packet sniffer; the Recycle Bin item now has a reason (the self-test flagged it whenever a Recycle Bin was not empty).

### 0.6 — Fix for deleting a Steam library; function, importance, quarantine, multi-disk analysis (2026-12-05)
- **Incident**: on 2026-12-05 "uninstall and clean leftovers" on the Steam game "樱姬" (only its uninstall entry was left; game files already gone) treated the whole `E:\steam` (the Steam client, the `steamapps` library of about 470 GB, `userdata`, `config`) as leftovers and deleted it permanently, and also deleted values in the Steam and Wallpaper Engine registry keys. Cause: `GuessLocation` fell back to the uninstaller's folder when no install location existed; Steam games uninstall via `"E:\steam\steam.exe" steam://uninstall/<id>`, so the install directory became `E:\steam`; `IsSafePath` did not protect Steam roots; `DeleteTree` bypasses the Recycle Bin.
- New `src/Guard.cs`: platform-folder protection, hosted-uninstall detection, name similarity, whole-directory checks.
- `AppScanner`: Steam games located only via `appmanifest`; inferred directories must resemble the program, must not be shared, must not contain other programs.
- `LeftoverScanner`: no path-based matching when the install directory is not trusted; big and inferred directories need confirmation and start unticked; re-check before deleting.
- New `src/Quarantine.cs`: same-volume quarantine, 7-day retention, restore, purge, purge-expired at startup.
- New `src/Knowledge.cs`, `src/Panels.cs`: main function, importance, detail card; new columns and filters on the apps page.
- Junk identification is location-aware and every item has a reason; GPU shader cache category; risk ≥ 2 cleaning goes to quarantine.
- Disk analysis accepts several disks and produces graded cleanup suggestions that can be acted on directly.
- New `src/SelfTest.cs` (`--selftest`) and `tools/dev-build.bat`; screenshot mode now uses `PrintWindow`, so it works with the display off.

### 0.5 — Robust deletion of stubborn files (2026-11-13)
- New `src/Force.cs`: privilege enablement; take ownership and reset DACL on files, folders, registry keys; repeated process kills to beat watchdogs; stop or kill services by PID.
- `Util.DeleteTree` rewritten: take ownership on access denied; schedule locked files for reboot deletion; honest byte counts.
- Leftover deletion: services disabled + stopped + killed + `sc delete`; protected registry keys deleted after taking ownership.
- Motivated by AlibabaProtect (684 access-denied items). Not yet verified on a real target.

### 0.4 — Batch, priorities, disk analysis (2026-11-12)
- Multi-select batch uninstall / force delete with one merged leftover list.
- Junk scoring with four priority levels; combined suggestions category; one-click selection by level; multi-row check toggling.
- Usage data from UserAssist; new "last used" and "advice" columns.
- New disk analysis page: donut chart, age distribution, three ranking lists.
- Project moved to `D:\GeekCleaner`; repository published.

0.1–0.4 were produced in one continuous working session on 2026-11-12.

### 0.3 — UI redesign
- Dark theme, sidebar, custom controls and list, program icon and desktop shortcut.
- Junk page became category cards + a virtual detail list; registry and file walks parallelised.

### 0.2 — Fixes after first self-review
- Vendor folders expanded into sub-programs; context-menu verb keys removed whole.

### 0.1 — First version
- Program list, uninstall + leftover scan, force delete, winget update; junk scan and clean on C: and D:.

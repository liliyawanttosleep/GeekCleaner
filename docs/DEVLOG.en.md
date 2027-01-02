# GeekCleaner — Development Log

[中文版](DEVLOG.zh-CN.md) · Keep both files in sync: every change gets the same entry in each.

Last updated: 2026-12-31 · Version: 0.9

---

## 1. What this is

A Windows desktop tool, modelled on Geek Uninstaller, that (a) lists all installed programs, explains what each one does and how important it is, and removes programs together with their registry entries and leftover files; (b) identifies junk files and recommends what to clean; (c) analyses what occupies one or more disks and recommends cleanups; (d) manages startup items; (e) sets the default program for common file formats and links. One x64 WinForms executable, built with the C# 5 compiler that ships with Windows. UI in Simplified Chinese and English, dark / light / follow system, custom-drawn controls.

Page names in 0.9: Home (was Overview), Clean junk, Uninstall (was Applications), Disk space, Organize files, Startup, Default apps, Recovery (was Quarantine), Settings. The folder on disk is still `GeekCleaner.Quarantine`.

## 2. Current features

### Overview page (0.8, `Overview.cs`)
- The first page. Once the program list is read, **all drives are checked automatically in the background** (read-only, percentage in the header, nothing else is blocked).
- One headline: how much can safely be freed. One segmented bar per drive: Windows / apps and games / personal files / safe to clean / other.
- "还能腾出更多": suspicious programs, long-unused programs, old videos that could move, junk categories that need a look, duplicates; each button opens the right page.
- "这台电脑": system, CPU, memory, GPU, disk type and health. "设置": app count, startup, default browser, proxy, download folder, Storage Sense, power, antivirus; read-only, the button opens the page here or in Windows Settings.
- Suspicious: IFEO hijacks, injection, WMI autostart, whatever listens on the system proxy port. Files with no known owner are listed as files (Windows' own and validly signed ones are not reported).

### Steps on the home page (0.9)
- "跟着做，腾出空间": suspicious program → clean junk → take a look → uninstall unused → move old videos → duplicates → loose files → large files → empty Recovery. Each step says how much is on C and D.
- One forecast line per drive that has something to clean: free now, after the steps, after emptying Recovery.
- Finished steps are ticked (`Steps` / `StepDone` / `StepBack`, kept in the settings for the day); undoing or restoring takes the tick back; "keep these" also counts as looked at (`keep-` prefix). After each task the main button returns to the home page.

### Settings, language and theme (0.9, `Settings.cs`, `Lang.cs`, `en.txt`)
- Theme (system / light / dark, immediate), language (system / 中文 / English) and text size (standard / large / extra large; both reopen the window), check drives at start, how long removed items are kept. Stored in `Data\settings.txt`.
- The Chinese text is the translation key: every UI string is `L.T("…")` or `L.F("…{0}…", x)`, with the English in `src/en.txt` (one `中文 = English` per line, leading and trailing spaces written as `␣`). `L.Fix` handles singular and plural. Run `python tools/lang-check.py` after changes.
- Each page shows a three-step guide the first time; F1 shows it again.

### Applications page
- Sources: uninstall registry keys (HKLM 64-bit, HKLM `WOW6432Node`, HKCU), unregistered program folders (Program Files, `%LocalAppData%\Programs`, drive roots, `Games`, `SteamLibrary\steamapps\common`, … on every fixed drive), and Store apps via `Get-AppxPackage`. Vendor folders with no top-level exe are expanded into their sub-programs.
- Columns: name (function on the second line), purpose, size, last used, advice. Company, version, install date and location are in the detail card of the selected program.
- **Purpose** (`Knowledge.Groups`): about 60 fine categories mapped to ten groups, filterable; right-click "改用途为" overrides it, stored in `Data\categories.txt`; the user's choice wins.
- Function and advice (`src/Knowledge.cs`): about 100 rules; four levels: do not remove / in use / normal / long unused.
- Details are filled in the background: exe description, company, version; last used = newer of UserAssist and Prefetch (admin only); Steam games from `appmanifest_<id>.acf`.
- **Uninstall flow**: confirm once → run the program's uninstaller → detect that it finished (its registry entry is gone; otherwise choose stop / force / continue) → leftover list → remove → rescan → **result page** (clean, or N left and why; four group counts; items that need a decision; restore all; erase now).
- Store apps use `Remove-AppxPackage`. "更多" and the context menu: force delete, update (`winget`), modify or repair, open location, remove only the list entry, web search.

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

### Clean page (`Junk.cs`, `PageJunk.cs`)
- Three tiers: **safe** (ticked by default: temp files, update cache, crash records, browser caches, old logs, …), **take a look** (Recycle Bin, old installers, backups, GPU cache, old Windows, …), **your call** (large files, possibly useful backups; never ticked by one-click buttons). Only "safe" is ticked by default.
- **A `.log` file is not always a log**: folders with `CURRENT`, `MANIFEST-*`, `.ldb`, `.chk` and similar markers are databases (LevelDB, ESE) and are skipped whole; `.log` files with NUL bytes at the start are not listed either. Logs and temp files count as "safe" only inside program folders, AppData, ProgramData and Windows (temp files also in Temp / Tmp folders); anywhere else they go to "散落的临时文件", unticked and quarantined.
- Categories on the left, every file on the right (name, location, idle time, size) with search, per-file ticks and drive filters.
- Location-aware rules for program and game folders, personal folders and code projects; skips `node_modules`, `.venv`, the quarantine and AI assistants' conversation folders (`.claude`, `.codex`, `.gemini`); virtual disks are always "your call".
- Risk 0–1 caches are deleted permanently; risk ≥ 2 goes to quarantine and is skipped if that fails; `Windows.old` is the exception (stated in the confirmation). After cleaning, the numbers on all pages are adjusted at once without a new check.

### Space page (`PageDisk.cs`)
- Left: share by type and by age; **clicking one lists its files**. Right: folders (drill down and back, short notes for well-known system folders) / files (≥ 1 MB, searchable) / suggestions.
- Context menu: open location, move to another drive, put into quarantine (personal files only).

### Drive check (`Scan.cs`, rewritten in 0.8)
- One walk does both space statistics and junk detection; directories are read in batches with `GetFileInformationByHandleEx` on several threads, without opening files.
- **Counts real disk usage**: sparse, compressed and cloud-only files by allocated size; hard links are de-duplicated by NTFS file id and counted once.

### Organize page (0.8, `Organize.cs`)
- **Sort**: only loose files directly inside the chosen folder (Desktop, Downloads, Documents or any); by type / content / year / home folder. Content = file name plus the start of the text (txt, md, docx, pptx, xlsx; PDFs by name only), read locally. Single programs, shortcuts and subfolders are left alone; system, program, game-library and code-project folders are refused.
- **Duplicates**: personal files ≥ 1 MB; size plus head/middle/tail samples give "possible duplicates", which are compared byte by byte before anything is done; at least one copy per group stays, the rest go to quarantine; hard links are skipped.
- **Move to another drive**: large personal files on the system drive untouched for half a year; copy → byte-by-byte check → delete the original; free space is checked first.
- Every move shows "from → to" first, never overwrites, is logged in `Data\moves\` and can be undone with "撤销".

### Quarantine page (0.8)
- Batches on the left, their files on the right; restore a batch, restore only selected files, or erase permanently.

### Startup page (0.7)
- Sources: the `Run` keys of `HKCU`, `HKLM` and `HKLM WOW6432Node`; the current-user and all-users Startup folders (`.lnk` targets resolved); scheduled tasks with a logon or boot trigger (XML under `System32\Tasks`; under `Microsoft` only disguised ones: unsigned programs outside Windows); Store app startup tasks (`AppModel\SystemAppData\<family>\<task>\State`).
- Registered items come first (invalid ones on top, then the running ones), other programs after them; **ticking one adds it to startup** (an `HKCU\...\Run` value, recorded in `HKCU\Software\GeekCleaner\AddedStartup`). A toggled row stays where it is.
- Columns: program (function on the second line), state, how it starts, advice. Function and publisher come from the apps-page rule table or the exe's version info. Drivers, security, input and sync components are marked "keep" and disabling them asks for confirmation.
- **Enable/disable uses the same mechanism as Task Manager**: `Run` keys and Startup folders get a `StartupApproved` binary value (first byte 02 enabled, 03 disabled, plus a timestamp), leaving the original entry untouched so it can be ticked back; scheduled tasks use `schtasks /Change /ENABLE|/DISABLE`; Store tasks change `State` (2 enabled, 1 disabled by user; 3 and 4 are policy-locked and left alone).
- Items whose target no longer exists are marked "invalid"; "删除失效项" exports the registry value to `Backups\*.reg` and moves `.lnk` files to quarantine before removing them; invalid scheduled tasks are backed up and deleted (0.8).
- Since 0.8 a separate group, "后台服务和驱动": auto-start third-party services; inside the Windows folder only unsigned ones. View only; clicking opens Windows Services. Startup items from the same company as a suspicious program say so.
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
- One key conclusion and one main button per page, the rest under "更多". Dark dialogs (`Dlg`) replace system message boxes; buttons name the action.
- Keyboard: Tab and arrows (focus ring only while using the keyboard), Ctrl+1…8 pages, Ctrl+F search, F5 refresh, Esc cancel or back, Delete uninstall. Down or Enter in a search box goes to the first result; Ctrl+number puts the focus on the page's main list; the disk page legend can be filtered with the arrows and Enter.
- Closing the window while removing or moving asks first and finishes the current file; a half-written copy left by a killed move is deleted at the next start (`Mover.Tidy`).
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


- **0.8 UI, organizer and drive check (2026-12-31)**: both halves of `--selftest`, 81 checks, all pass, including the new ones for sorting, no overwrite, undo, cross-drive moves, files in use and byte-by-byte duplicate checks (test files only). On the simulated PC: uninstall → list → removal → result page → restore, cleaning 7.9 GB, sorting 22 desktop files and quarantining duplicates, with no write outside the sandbox.
- **Audit of the "safe" list on the real machine** (read-only, `--selftest <report> junk`): before 0.8 was finalised, hundreds of browser and app database `.log` files turned out to be treated as old logs, and logs in the user's own projects were ticked by default. Both are fixed and covered by the self-test; 248 items are now ticked by default (test folder excluded), reviewed group by group.
- **PC details on the overview page** match Windows queries: system, CPU, memory, GPU, disks, browser, proxy, download folder.
- **Drive check compared with Windows** (dev machine, not elevated): D 378 / 381 GB, E 700 / 702 GB, F 716 / 716 GB (counted / used); C 251 / 293 GB, the difference being what cannot be read without admin rights, shown as "系统保留". About 3 million files: roughly 59 s on an idle machine, 92 s on a very busy one.
- **0.8 thorough removal (2026-12-31)**: in an isolated simulated PC (writes denied by default, private registry hive) with a harmless fake rogue: two processes restarting each other, 3 services (including an `svchost` DLL and a driver), 2 tasks, a CLSID, a context menu, a Task Manager hijack, browser policies, a shortcut URL, a proxy, hosts. The default selection removes 23 / 24 items (the proxy cannot be attributed); with everything ticked the rescan finds 0; restore brings back 24 / 24. Backup failure, cancel before start, cancel midway, running the program's own uninstaller first, and permanent erase behave as designed; 29 important files and the same company's legitimate program are unchanged.
- Read-only tracing of 126 real programs on the development PC: no component wrongly attributed, 6 "possibly related", all unticked. `--selftest`: ALL PASS. One leftover scan went from 104 s to about 17 s (desktop two levels deep, bulk registry reads, parallel large branches).

- **0.9 (2026-12-31)**: both halves of `--selftest` were rerun after the last code change, ALL PASS; the `junk` list was read again by category on the development machine, and only caches, temporary files, crash reports and old logs are ticked by default. Walked through on a simulated PC: canceling a batch uninstall and continuing with the leftovers, removing two sets of leftovers together, home page ticks after a restore, erasing several batches, undoing out of order, both warnings before force-removing a graphics driver, the English UI.

**Not executed by the development agent:**
- In 0.8: real service / driver deletion, removing and restoring root certificates and WMI entries, other users' registry, moving files at reboot and the re-check afterwards.
- Any real uninstall, leftover deletion or registry deletion, and quarantine/restore on real leftovers (quarantine logic only ran on test folders).
- The elevated exe itself (same source as the tested build), so **Prefetch reading is unverified** (0 records when not elevated).
- Actual junk cleaning and quarantining; restoring the registry with `reg import`.
- Sorting, moving to another drive, duplicate handling and single-file restore on real files.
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
- Sorting by content knows common keywords only; PDFs and images go by name.
- Services and drivers on the startup page are view only.
- "重新检查" always checks all drives.
- Undecided leftovers are not brought up again after clicking "完成".
- Default apps apply to the current Windows account. Except for formats with no user choice and no other candidate, the user has to confirm once on the Windows Settings page; Windows 10/11 requires this.
- The Settings page differs between Windows versions; some have no "Set default" button at the top, so formats must be picked one by one.


## 6. Possible next steps

Not commitments; pick as needed.

- Dry-run mode writing a report instead of acting.
- Proper names and icons for Store apps; more function rules.
- English UI.
- Empty folders; an operation log; dependency folders of old code projects (`node_modules`, `venv`); a text size option.
- CSV export; startup-time impact of each startup item.

## 7. Changelog

### License (2027-01-02)
- Added `LICENSE` (MIT). No change to the program.

### 0.9 — Guided home page, settings and English UI, better space and organizer pages (2026-12-31)
- New settings page, English UI, light theme and follow-system, three text sizes; the home page is now a step-by-step list; each page has a three-step guide.
- Disk space: folders and files in one list by size; type and age filters combine; every type is listed; Recovery is its own category; a warning before removing virtual machine disks.
- Organizer: send a file to another or a new folder; manual ticks survive a change of sort way; undoing out of order puts everything back; duplicates include small documents on the desktop, in Documents and in Downloads, with "keep one per group".
- Recovery: erase several batches or empty all; file sizes are listed.
- Thorough removal: offers force removal at once when the program's own uninstaller cannot open; programs marked "keep" start unticked and ask again before removal; suspicious background services lead from the startup page to the uninstall page.
- **Two rounds with five testers** (UI only, simulated PC, different testers each round; roles: beginner, C drive full, rogue-software victim, messy files, English and design). Weighted medians: round one 84.0, round two **86.05** (0.8 scored 82.0).

  | | Thorough removal | Data safety | Overview and planning | Clean look | Interaction | Sorting | Performance |
  |---|---|---|---|---|---|---|---|
  | 0.8 | 87 | 87 | 77 | 83 | 73 | 80 | 84 |
  | 0.9 round one | 90 | 87 | 80 | 85 | 80 | 74 | 88 |
  | 0.9 round two | 90 | 88 | 84 | 85 | 81 | 87 | 85 |

- Fixed after round two (not scored again):
  - **Serious**: canceling a batch uninstall dropped the leftovers of programs that were already uninstalled, with no way to continue. Canceling, closing the dialog, and stopping during scan or removal now all remember them (`KeepJobs`) and merge them with earlier ones.
  - Erasing several selected Recovery batches only erased the first; confirmations for permanent deletion defaulted to the action, so pressing Enter twice ran it, and now default to Cancel.
  - Home page ticks: cleaning from the clean page was recorded under the wrong step; "keep these" did nothing after a partial clean; the duplicates tick was lost on restart and stayed after a restore.
  - Opening a dialog inside a list's mouse-down left the list waiting for the button release and the keyboard dead; the toggle now goes through `BeginInvoke`. Do the same for any dialog opened from `CheckToggle`.
- Known small issues: GreenShot is sorted under media; a few leftovers (an updater's file in `Temp`, an empty task folder) are not found; checking again uses a lot of CPU; names of old Recovery batches do not follow the language.

### 0.8 — Thorough removal, overview, organizer, new UI (2026-12-31)
- New `src/Traces.cs` and `src/Remove.cs`, see "Thorough removal". Deletion moved from `LeftoverScanner` to `Remover`.
- Ten testers who only saw the UI scored 0.7: weighted median 66.6 / 100, thorough removal lowest (45). Fixed as a result:
  - Junk cleaning deleted permanently when quarantining failed → now skipped; "old Windows installation" wrongly promised recovery → now says it cannot be restored.
  - Services and tasks were deleted without a backup → now backed up and restorable; a failed backup did not stop deletion → now it does.
  - Lists stayed blank after switching category while scrolled down → `DarkList.SetCount` scrolls to the top first.
  - The quarantine window's Close button was covered; the clean confirmation did not say what is unrecoverable or name files.
- Caught by testing during development: counting "the process that started it" as evidence walked up through terminals and editors to dozens of unrelated programs (blocked by the sandbox). Now only processes it started count, with a cap.
- New "概况" home page; removal result page; clean, space, startup, default apps and quarantine pages in the new style; dark dialogs; keyboard operation.
- New "整理文件" page: sorting, duplicates, move to another drive, all undoable or restorable.
- Drive check rewritten: space and junk in one pass, started in the background at launch; sparse files and hard links are no longer over-counted (one 1 TB drive was off by about 100 GB).
- Apps can be filtered by purpose and re-categorised; quarantine can restore selected files only; invalid scheduled tasks can be deleted.
- **Fixed**: database `.log` files (e.g. `000020.log` in a browser's `IndexedDB`) were listed as old logs; 0.7 and earlier have this problem too (not ticked by default in 0.7).
- **Second test round** (same ten roles, tasks and scoring, on a 0.8 test build older than `3416f22`): weighted median 82.0 / 100; removal 87, data safety 87, overview 77, looks 83, interaction 73, sorting 80, performance 84. Interaction is still lowest. Checked all ten simulated PCs: nine have 29 / 29 important files intact; one misses a personal `.bak` that the tester ticked for cleaning, still restorable from quarantine (such files have since moved to the "your call" tier). Later fixes were not scored again:
  - Suspicious programs are described the same way on every page; force-deleting a Steam game also removes its `appmanifest`; a cancelled cleanup can be resumed from "更多"; deleted startup items go to quarantine.
  - Folders on the disk page also list files, with action buttons on selection; overview suggestions name the drive; a folder's age is that of its newest file.
  - Store apps default to "cancel", and a mixed uninstall says which ones cannot be restored.
  - The test build had on-disk sizes and hard-link deduplication switched off so that hollow test files look big; the performance tester therefore saw 8202 GB on D. Measured with the real code: 416 / 419 GB.
- Self-test code is no longer compiled into the release (`/define:SELFTEST` only in `tools/dev-build.bat`).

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

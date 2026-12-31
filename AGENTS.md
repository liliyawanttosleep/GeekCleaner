# AGENTS.md

Guidance for AI coding agents (and humans) picking up this project.
中文读者请直接看 [docs/DEVLOG.zh-CN.md](docs/DEVLOG.zh-CN.md)，内容与本文件加英文日志等价。

## Read first

1. [docs/DEVLOG.en.md](docs/DEVLOG.en.md) — full status, architecture, verification record, known limits, ideas. ([中文版](docs/DEVLOG.zh-CN.md))
2. `build.bat` — the whole build.

**When you change the project, append an entry to both DEVLOG files** (same content, two languages) and update their "Current features" and "Verification status" sections. That log is how the next agent learns where things stand.

## Hard constraints

- **C# 5 only.** The compiler is the one bundled with .NET Framework 4.x (`csc.exe` v4.0.30319). Not available: string interpolation (`$""`), `?.`, `nameof`, `out var`, expression-bodied members, auto-property initializers, pattern matching, tuples syntax, local functions, `catch when`. `async`/`await`, lambdas, LINQ and `Tuple.Create` are fine.
- **No external packages.** Only assemblies in the default `csc.rsp` (System, System.Core, System.Drawing, System.Windows.Forms, …).
- **x64, WinForms, single exe.** UI is hand-built in code; there is no designer file.
- **UI language is Simplified Chinese.** Source files are UTF-8; always compile with `/codepage:65001`.

## Safety rules for this codebase

This program deletes files and registry keys with administrator rights. Keep these invariants:

- Nothing is deleted without the user confirming a visible list.
- Any path removed as a whole directory must pass `Util.IsSafePath` (drive roots, Windows, Program Files, the user profile and their parents) **and** `Guard.CheckWholeDir` (Steam libraries and their `steamapps`/`common`/`userdata`/`config`, other launcher roots, directories containing those, directories containing another program's install dir). `Remover` re-checks right before acting.
- **Never take an install directory from the uninstaller's location without `Guard.NameLike` and `Guard.IsHostedUninstall`.** Steam games are located only via `appmanifest_<id>.acf` (`AppScanner.ResolveSteam`). This is the 2026-12-05 bug that deleted a whole Steam library (see the 0.6 changelog).
- Registry values, services, firewall rules, tasks and shortcuts are matched by path only when the install directory is trusted (`instSure`).
- Path matching uses `Util.ContainsPath`, which requires a path boundary after the match so `C:\App` does not match `C:\App2`.
- Everything is backed up before deletion (`Remover.Backup`, into the quarantine batch's `_meta\`); **an item whose backup fails must not be deleted**. Older `.reg` backups are in `Backups\` (git-ignored: never commit it).
- **Tracing evidence** (`Tracer.Score`): never count "what started it", never accept a file of another known program or a signed file in the Windows directory, keep the 3-point threshold and the cap. Files inside the Windows directory are only ever single unsigned files (`SysFile`), re-checked before removal.
- Never kill a process that lives in the Windows directory (shared `svchost`).
- Files and folders are moved to the same-volume quarantine (`Quarantine.Session`, `X:\GeekCleaner.Quarantine\`, 7 days) instead of being deleted; locked items are moved at reboot (`Session.MovePieces`), never deleted directly. Junk cleaning quarantines risk ≥ 2 items and skips them if that fails.
- Large (≥ 20 GB), name-mismatched (≥ 2 GB) and inferred-install-dir leftovers start unticked with a "please confirm" note.
- Junk items whose importance cannot be judged (`Risk == 3`, e.g. large files) are capped at the lowest priority level and are never selected by the one-click buttons.
- The force-delete helpers in `Force.cs` (take-ownership, ACL reset, process/service kill, reboot-delete) only ever run on paths the user ticked in a confirmation list.
- **Startup items** (`StartupManager`): disabling never deletes the original entry; it writes `StartupApproved` (Run keys, Startup folders), `schtasks /DISABLE` (tasks) or `State = 1` (Store tasks). Only items added by GeekCleaner (`HKCU\Software\GeekCleaner\AddedStartup`) are removed on untick. Policy-locked Store tasks (State 3/4) are not touched. Deleting an invalid item backs it up first.
- **Default apps** (`Assoc`): only do what Windows allows — create/reuse a ProgId, add it to `OpenWithProgids`, register Capabilities. **Never compute or write `UserChoice` / `UserChoiceLatest` hashes, never delete an existing user choice, never bypass UCPD.** When `Assoc.Set` returns `Assoc.NeedConfirm`, the UI opens the program's page in Windows Settings (`Assoc.SettingsUri`) and re-checks with `Assoc.Effective`. Report honestly which formats changed.
- **After changing any of the above, run `--selftest` and make sure it reports `RESULT: ALL PASS`.**
- **Do not run destructive paths against the developer's real machine while testing.** Use the read-only scans and the screenshot mode below.

## How to test without admin rights

`GeekCleaner.exe` has a manifest requiring elevation, so an agent usually cannot launch it. Build a non-elevated copy:

```bat
tools\dev-build.bat
```

That produces `tools\out\GeekCleaner-dev.exe` (same source, `tools\test.manifest`). Then:

- `tools\out\GeekCleaner-dev.exe --selftest tools\out\selftest.txt` — logic checks, launcher-root protection, a replay of the 2026-12-05 incident, a real (read-only) program and Steam scan, a D: junk scan and a quarantine round trip on files it creates in `tools\out`. Exit code 0 = all pass.
- `tools\out\GeekCleaner-dev.exe --shot tools\out` — loads the app list, runs a junk scan and a disk analysis on drive D (read-only), saves `apps.png`, `junk.png`, `disk.png`, `disk-folders.png`, and exits. Uses `PrintWindow`, so it works with the display off. From PowerShell use `Start-Process ... -Wait` (running it via `cmd /c start /wait` from git-bash has produced no images). `tools\dev-shots.bat` does build + shot.

- `--shot` also saves `startup.png` and `assoc.png` (the 压缩包 group selected).
- `tools\out\GeekCleaner-dev.exe --assoctest tools\out\assoctest.txt [dialog]` — **writes to the registry** (test extension `.gcassoctest`, ProgIds `GeekCleanerTest.*`, Run value `GeekCleanerSelfTest`; all removed at the end). **Run it outside the Claude desktop app**: the app is MSIX, so `HKCU` writes from a session are redirected to a private hive and Windows never sees them. Use a one-off scheduled task, e.g. register `GeekCleanerAssocTest` (Interactive, Limited) with that command line, start it, wait for the report, unregister it. With `dialog` it opens the Settings page for the test handler and waits up to 3 minutes for someone to pick it.
- Source edits: the Bash tool turns `\\` into `\` inside heredocs, which has corrupted regex `\b` into backspace characters before. Edit C# with the Edit tool, or have Python write backslashes via `chr(92)`; afterwards check that `grep -P '[\x00-\x08]' src/*.cs` finds nothing.

Both outputs contain the machine's real program names and paths: **never commit them** (`tools\out\` and `preview-*.png` are git-ignored).

## Layout

| File | Role |
|---|---|
| `src/Common.cs` | `Util` (paths, sizes, `DeleteTree`, protected-path list, process helpers), `Native` P/Invoke |
| `src/Force.cs` | `Force` — privilege enablement, take-ownership + ACL reset, watchdog-beating process kill, stop-or-kill services |
| `src/Guard.cs` | `Guard` — Steam libraries and manifests, launcher roots, hosted-uninstall detection, `NameLike`, `CheckWholeDir` |
| `src/Quarantine.cs` | `Quarantine` — move-to-quarantine sessions, list, restore (with `reg import`), purge, purge expired |
| `src/Knowledge.cs` | `Knowledge` — rule table for category / main function / importance floor; `Classify`, `Rate` |
| `src/Apps.cs` | `AppEntry`, `AppScanner` (registry / portable / Store, `ResolveSteam`, safe `GuessLocation`, `ValidateGuesses`, `Enrich`, Prefetch), `Usage` (UserAssist) |
| `src/Traces.cs` | `Tracer` — finds hidden components by scored evidence; `Sys` — signatures, autostart targets, proxy, shortcuts, certificates, WMI, fast registry reads |
| `src/Leftovers.cs` | `LeftoverScanner` — registry walk, services, firewall, tasks, components, system changes, files; guard checks |
| `src/Remove.cs` | `Remover` — back up, stop, remove, re-check after reboot |
| `src/Junk.cs` | `JunkScanner` — categories, location-aware full-drive walk, scoring with reasons, cleaning |
| `src/Analyze.cs` | `DiskAnalyzer` (read-only stats, `DiskStats.Combine` for several disks), `Advisor` (cleanup suggestions), `AnalysisView` (donut) |
| `src/Theme.cs` | colours, fonts, `Logo` (vector icon), custom controls (`Btn`, `Chip`, `SearchBox`, `Sidebar`, `DarkList`, …) |
| `src/Panels.cs` | `AppDetail` (detail card on the apps page), `QuarantineForm` |
| `src/MainForm.cs` | apps, junk and disk pages and the UI shell; `Program.Main`; `--shot`, `--selftest`, `--assoctest` |
| `src/Pages2.cs` | partial `MainForm`: the 开机启动 and 默认应用 pages |
| `src/Startup.cs` | `StartupItem`, `StartupManager` — scan Run keys / Startup folders / tasks / Store tasks, enable/disable, add, remove, delete invalid |
| `src/Assoc.cs` | `FileType`, `Handler`, `RegApp`, `Assoc` — format catalog, current handler, candidate programs, ProgId and Capabilities registration, verification, Settings URI, change log |
| `src/LeftoverForm.cs` | confirmation dialog for leftovers |
| `src/SelfTest.cs` | `--selftest` (read-only) and `--assoctest` (writes test registry values; run outside the Claude app) |
| `tools/IconGen.cs` | renders `Logo` into a multi-size `.ico` |
| `tools/dev-build.bat` | non-elevated test build |

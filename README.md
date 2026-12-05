<p align="center"><img src="docs/icon.png" width="120" alt="GeekCleaner icon"></p>

# GeekCleaner

**English** | [简体中文](README.zh-CN.md)

A Windows uninstaller and disk cleaner in the spirit of Geek Uninstaller: it lists every installed program, removes a program together with its registry entries and leftover files, finds junk files and ranks them by cleaning priority, shows what is taking up a disk, manages startup items, and sets the default program for common file formats.

Single `.exe`, no installer, no dependencies beyond the .NET Framework 4.x that ships with Windows 10/11. The interface is in Simplified Chinese.

## Features

- **Applications** — lists programs from the registry (64-bit, 32-bit, per-user), unregistered/portable program folders on all fixed drives, and Microsoft Store apps. Each program shows its **main function, developer, size, install date, last used date and importance level** (core / important / normal / removable); a detail card explains the reasoning and gives advice. Search, filter by type (including games and removable), sort by any column.
- **Uninstall + leftover cleanup** — runs the program's own uninstaller, then scans the registry, services, firewall rules, scheduled tasks, app-data folders and shortcuts. Everything found is listed for review first.
- **No collateral damage** — Steam and other game-platform libraries, system folders and folders holding other programs are protected and never treated as leftovers; when the install location is not trustworthy, nothing is matched by path; large folders start unticked and need confirmation.
- **Quarantine** — removed files and folders are first moved to a quarantine on the same disk and can be restored with one click for 7 days (together with the registry backup), then purged automatically. Registry items are backed up to a `.reg` file before deletion.
- **Force delete / batch mode** — scan and clean without a working uninstaller; select several programs with Ctrl/Shift.
- **Junk cleanup** — judged by type, location, idle time and size: files inside programs, games and code projects are protected, every item states why it is listed, four priority levels with one-click selection.
- **Disk analysis** — analyse several drives at once: donut chart by file type, folder sizes, file-age distribution, largest files, extension ranking, plus graded cleanup suggestions you can act on with a double-click.
- **Startup** — everything that starts with Windows is pinned at the top (Run keys, Startup folders, scheduled tasks, Store apps) with its function, publisher and advice. Untick to disable (same mechanism as Task Manager, reversible); tick a program in the "other programs" group to add it to startup.
- **Default apps** — 51 common formats (links, PDF, spreadsheets, documents, images, video, audio, archives, …): pick a format, see the programs that can open it, choose one, and it applies to the whole Windows account (e.g. archives → 7-Zip, so double-clicking an archive opens 7-Zip, which asks for the password of encrypted ones). Where Windows requires confirmation, the program's page in Windows Settings opens and one click finishes it; GeekCleaner never forges user choices or bypasses system protection.
- **Updates** — hands off to `winget` for upgrading a program or listing all available upgrades.

## Download

Get `GeekCleaner.exe` from [Releases](https://github.com/liliyawanttosleep/GeekCleaner/releases/latest) and run it (it asks for administrator rights).

## Build

Requires only Windows with .NET Framework 4.x (present by default). No SDK, no NuGet.

```bat
build.bat
```

This regenerates `src\app.ico` from the vector drawing code and compiles `GeekCleaner.exe` with the C# compiler at `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`.

The program requests administrator rights on start (it needs them to read and delete system-wide items).

## Safety

This tool deletes files and registry keys. Files and folders are first moved to a quarantine (`X:\GeekCleaner.Quarantine\`) and can be restored from the app for 7 days; registry deletions are backed up under `Backups\`. Review every list before confirming.

Versions 0.5 and earlier have a serious bug: uninstalling a Steam game whose files were already gone could delete the entire Steam folder (with all games) as "leftovers". **Please upgrade to 0.6 or later**; see the [development log](docs/DEVLOG.en.md).

## For contributors and AI agents

Start with [AGENTS.md](AGENTS.md), then read the development log: [English](docs/DEVLOG.en.md) · [中文](docs/DEVLOG.zh-CN.md). It records what is built, what has and has not been verified, the constraints of the toolchain, and ideas for next steps.

<p align="center"><img src="docs/icon.png" width="120" alt="GeekCleaner icon"></p>

# GeekCleaner

**English** | [简体中文](README.zh-CN.md)

A Windows uninstaller and disk cleaner in the spirit of Geek Uninstaller: see what fills your drives, remove programs completely, clean junk and tidy up files.

Single `.exe`, no installer, no dependencies beyond the .NET Framework 4.x that ships with Windows 10/11. The interface is in English or Simplified Chinese, with dark, light and follow-system themes.

## Features

- **Guided home page** — what fills each drive, how much you can free, and what to do first, step by step, with a forecast per drive. Also shows what your PC is and which settings matter. Drives are checked in the background at start.
- **Thorough uninstall** — runs the program's own uninstaller, then traces hidden components, services, tasks, browser policies, proxy, hosts and registry entries, shows each with a reason, removes what you confirm, and scans again to prove it is gone.
- **Cleaning** — three tiers: safe, take a look, your call. Only safe items are ticked by default.
- **Disk space** — by type, by age, by folder; click through to the actual files.
- **Organize files** — sort loose files by type, content or year; find duplicates; move old large files to another drive. You see the plan first, nothing is overwritten, everything can be undone.
- **Startup and default apps** — reversible switches, a view-only list of third-party background services, and one place to choose which program opens which file.
- **Recovery** — removed files stay restorable for 7 days (adjustable), as a batch or one by one.
- **Settings** — theme, language, text size, checking at start, how long removed files are kept.
- **No collateral damage** — game libraries, system folders and other programs' folders are protected; an item that cannot be backed up is not deleted.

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

This tool deletes files and registry keys. Files and folders are first moved to a quarantine (`X:\GeekCleaner.Quarantine\`) and can be restored from the app for 7 days; registry entries and system changes are backed up with them. Review every list before confirming.

Versions 0.5 and earlier have a serious bug: uninstalling a Steam game whose files were already gone could delete the entire Steam folder (with all games) as "leftovers". **Please upgrade to 0.6 or later**; see the [development log](docs/DEVLOG.en.md).

## For contributors and AI agents

Start with [AGENTS.md](AGENTS.md), then read the development log: [English](docs/DEVLOG.en.md) · [中文](docs/DEVLOG.zh-CN.md). It records what is built, what has and has not been verified, the constraints of the toolchain, and ideas for next steps.

## License

[MIT](LICENSE)

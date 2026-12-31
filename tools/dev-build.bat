@echo off
rem Build a NON-elevated copy into tools\out\GeekCleaner-dev.exe (for self-test and screenshots; does not need admin).
cd /d "%~dp0.."
if not exist tools\out mkdir tools\out
set CSC="%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set SRC=src\Common.cs src\Lang.cs src\Force.cs src\Guard.cs src\Quarantine.cs src\Knowledge.cs src\Apps.cs src\Traces.cs src\Leftovers.cs src\Remove.cs src\Junk.cs src\Scan.cs src\Analyze.cs src\Theme.cs src\Ui.cs src\Panels.cs src\LeftoverForm.cs src\MainForm.cs src\Overview.cs src\PageJunk.cs src\PageDisk.cs src\Organize.cs src\Startup.cs src\Assoc.cs src\Pages2.cs src\Settings.cs src\SelfTest.cs
%CSC% /nologo /nowarn:0649 /define:SELFTEST /target:winexe /platform:x64 /codepage:65001 /r:System.IO.Compression.dll /main:GeekCleaner.Program ^
  /win32manifest:tools\test.manifest /win32icon:src\app.ico /resource:src\app.ico,GeekCleaner.app.ico /resource:src\en.txt,GeekCleaner.en.txt ^
  /out:tools\out\GeekCleaner-dev.exe %SRC%
if errorlevel 1 (echo BUILD FAILED & exit /b 1)
echo BUILD OK: tools\out\GeekCleaner-dev.exe

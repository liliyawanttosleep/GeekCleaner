@echo off
rem Build a NON-elevated copy and capture screenshots of the pages (read-only scans of drive D).
rem Output: tools\outpps.png, junk.png, disk.png, disk-folders.png  (git-ignored: they show the real machine's programs and paths)
cd /d "%~dp0.."
call tools\dev-build.bat || exit /b 1
start /wait "" tools\out\GeekCleaner-dev.exe --shot "%CD%	ools\out"
echo Screenshots written to tools\out

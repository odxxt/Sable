@echo off
setlocal
rem Let the selected shell load its own Windows modules when called from pwsh.
set "PSModulePath="
if "%~1"=="" (
    echo Usage: Sable.cmd version ^| check ^| update ^| notify-on ^| notify-off
    exit /b 0
)
rem Prefer PowerShell 7 when available. For Windows PowerShell's unconfigured
rem client default only, request RemoteSigned for this child process.
set "shell=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
set "options="
if exist "%ProgramFiles%\PowerShell\7\pwsh.exe" set "shell=%ProgramFiles%\PowerShell\7\pwsh.exe"
"%shell%" -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; if ((Get-ExecutionPolicy -List).ExecutionPolicy -ne 'Undefined') { exit 1 }; exit 0"
if not errorlevel 1 set "options=-ExecutionPolicy RemoteSigned"
rem Read the whole block before the updater replaces this command file.
(
    "%shell%" -NoProfile -NonInteractive %options% -File "%~dp0install.ps1" -InstallDir "%~dp0." -SableAction "%~1"
    exit /b
)

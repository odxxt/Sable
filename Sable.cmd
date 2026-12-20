@echo off
setlocal DisableDelayedExpansion
rem Let the selected shell load its own Windows modules when called from pwsh.
set "PSModulePath="
if "%~1"=="" (
    echo Usage: Sable.cmd version ^| check ^| update ^| notify-on ^| notify-off
    exit /b 0
)
rem Prefer PowerShell 7 when available. For Windows PowerShell's unconfigured
rem client default only, request RemoteSigned for this child process.
set "shell=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%ProgramFiles%\PowerShell\7\pwsh.exe" set "shell=%ProgramFiles%\PowerShell\7\pwsh.exe"
if /i "%~1"=="update" if /i "%~2"=="staged-update" if /i "%~f0"=="%SABLE_CMD_BOOTSTRAP%" goto run
set "SABLE_CMD_INSTALL=%~dp0."
if /i "%~1"=="update" goto stage

:run
set "options="
"%shell%" -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; if ((Get-ExecutionPolicy -List).ExecutionPolicy -ne 'Undefined') { exit 1 }; exit 0"
if not errorlevel 1 set "options=-ExecutionPolicy RemoteSigned"
"%shell%" -NoProfile -NonInteractive %options% -File "%SABLE_CMD_INSTALL%\install.ps1" -InstallDir "%SABLE_CMD_INSTALL%" -SableAction "%~1"
exit /b %errorlevel%

:stage
rem cmd.exe reopens the running batch after PowerShell returns. Transfer control
rem to a temporary copy outside the app folder so it can move during an update.
rem File.Copy refuses to overwrite an existing file even if a name collides.
set "SABLE_CMD_SOURCE=%~f0"
set "SABLE_CMD_BOOTSTRAP=%TEMP%\Sable-update-%RANDOM%-%RANDOM%-%RANDOM%.cmd"
"%shell%" -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; [IO.File]::Copy($env:SABLE_CMD_SOURCE,$env:SABLE_CMD_BOOTSTRAP)"
if errorlevel 1 exit /b 1
pushd "%~dp0.." || exit /b 1
"%SABLE_CMD_BOOTSTRAP%" update staged-update

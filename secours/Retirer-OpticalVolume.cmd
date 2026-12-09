@echo off
rem Script de secours OpticalVolume : lance Retirer-OpticalVolume.ps1 (PowerShell 5.1).
rem Le script PowerShell demande lui-meme l'elevation (Start-Process -Verb RunAs) si besoin.
rem Arguments transmis tels quels (ex. -Simulation).
setlocal
set "PSEXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
rem Depuis un cmd 32 bits, Sysnative donne le PowerShell 64 bits (vue 64 bits du registre).
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "PSEXE=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%PSEXE%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Retirer-OpticalVolume.ps1" -Pause %*
exit /b %ERRORLEVEL%

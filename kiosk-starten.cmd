@echo off
rem Startet den Digitalen Kiosk. Beenden mit Strg+C oder Fenster schliessen.
cd /d "%~dp0"
Kiosk.Host.exe %*
pause

@echo off
rem Erzeugt das Linux-Paket "kiosk-linux.tar.gz" (z. B. fuer einen Proxmox-Container mit Debian).
cd /d "%~dp0"
echo Baue Digitaler Kiosk fuer Linux (64 Bit) ...
if exist publish-linux rmdir /s /q publish-linux
dotnet publish src\Kiosk.Host -c Release -r linux-x64 --self-contained true -o publish-linux
if errorlevel 1 (
  echo.
  echo FEHLER beim Veroeffentlichen. Bitte die Meldungen oben pruefen.
  pause
  exit /b 1
)
copy /y "linux\install.sh" "publish-linux\install.sh" >nul
copy /y "linux\kiosk.service" "publish-linux\kiosk.service" >nul
tar -czf kiosk-linux.tar.gz -C publish-linux .
echo.
echo Fertig: kiosk-linux.tar.gz
echo Optional Daten mitnehmen (Kiosk vorher beenden):
echo   tar -czf kiosk-daten.tar.gz -C "%LOCALAPPDATA%\DigitalerKiosk" .
pause

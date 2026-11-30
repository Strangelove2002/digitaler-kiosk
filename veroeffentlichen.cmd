@echo off
rem Erzeugt eine eigenstaendige Programmversion im Ordner "publish".
rem Auf dem Zielrechner muss dafuer kein .NET installiert sein.
cd /d "%~dp0"
echo Baue Digitaler Kiosk fuer Windows (64 Bit) ...
dotnet publish src\Kiosk.Host -c Release -r win-x64 --self-contained true -o publish
if errorlevel 1 (
  echo.
  echo FEHLER beim Veroeffentlichen. Bitte die Meldungen oben pruefen.
  pause
  exit /b 1
)
copy /y "kiosk-starten.cmd" "publish\kiosk-starten.cmd" >nul
echo.
echo Fertig. Den Ordner "publish" auf den Zielrechner kopieren (z. B. nach C:\Kiosk)
echo und dort "kiosk-starten.cmd" doppelklicken.
pause

@echo off
rem Installa l'Assistente IA in Revit 2026. Chiudi Revit prima di lanciarlo.
set DEST=%APPDATA%\Autodesk\Revit\Addins\2026
if not exist "%DEST%" mkdir "%DEST%"
rem Rimuove la versione precedente, comprese DLL non piu' usate
if exist "%DEST%\RevitAssistente" rmdir /S /Q "%DEST%\RevitAssistente"
copy /Y "%~dp0RevitAssistente.addin" "%DEST%\" >nul
xcopy /E /I /Y "%~dp0RevitAssistente" "%DEST%\RevitAssistente" >nul
if errorlevel 1 (
  echo Installazione NON riuscita. Revit e' chiuso?
) else (
  echo Assistente IA installato. Apri Revit 2026: trovi la scheda "Assistente IA".
)
pause

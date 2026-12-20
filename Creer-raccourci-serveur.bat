@echo off
setlocal
rem ---------------------------------------------------------------------------
rem  Cree un raccourci "Serveur RemoteAdmin" sur le Bureau.
rem  Fonctionne sur n'importe quel PC : le raccourci pointe vers le
rem  RemoteAdmin.Server.exe trouve a cote de ce script (ou dans le build du depot).
rem ---------------------------------------------------------------------------

set "EXE=%~dp0RemoteAdmin.Server.exe"
if not exist "%EXE%" set "EXE=%~dp0src\RemoteAdmin.Server\bin\Release\net8.0-windows\RemoteAdmin.Server.exe"
if not exist "%EXE%" set "EXE=%~dp0src\RemoteAdmin.Server\bin\Debug\net8.0-windows\RemoteAdmin.Server.exe"

if not exist "%EXE%" (
    echo RemoteAdmin.Server.exe introuvable.
    echo Placez ce .bat a cote de RemoteAdmin.Server.exe puis relancez-le.
    pause
    exit /b 1
)

powershell -NoProfile -ExecutionPolicy Bypass -Command "$exe = '%EXE%'; $lnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Serveur RemoteAdmin.lnk'; $s = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk); $s.TargetPath = $exe; $s.WorkingDirectory = Split-Path $exe; $s.IconLocation = $exe; $s.Save(); Write-Host 'Raccourci cree sur le Bureau :' $lnk"

if errorlevel 1 (
    echo Echec de la creation du raccourci.
    pause
    exit /b 1
)
exit /b 0

@echo off
rem Starts the Argus web server (dashboard) for a local demo.
cd /d "%~dp0.."

rem If a server is already running, do not build/start a duplicate: just open the dashboard.
tasklist /FI "IMAGENAME eq argus-server.exe" 2>nul | find /I "argus-server.exe" >nul
if not errorlevel 1 (
  echo Argus server is already running - opening the dashboard.
  start "" http://localhost:8080
  exit /b
)

set "AGENT_BIN=%~dp0..\src\RemoteAdmin.Agent.Linux\bin\Release\net8.0\argus-agent.exe"
set "AGENT_WIN=%~dp0..\..\RemoteAdmin-Client\RemoteAdmin.Client.exe"
echo Starting Argus server on http://localhost:8080 ...
start "Argus Server" cmd /k dotnet run --project src\RemoteAdmin.Server.Linux -c Release -- --port 4445 --web-port 8080 --access-key demo123 --psk demo-psk --agent-binary "%AGENT_BIN%" --agent-binary-win "%AGENT_WIN%"
timeout /t 4 >nul
start "" http://localhost:8080

@echo off
rem Stops the local Argus server and agent.
taskkill /IM argus-server.exe /F >nul 2>&1
taskkill /IM argus-agent.exe /F >nul 2>&1
echo Argus stopped.
timeout /t 2 >nul

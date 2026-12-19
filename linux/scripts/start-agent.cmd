@echo off
rem Starts the Argus agent and connects it to the local server.
cd /d "%~dp0.."
if exist "src\RemoteAdmin.Agent.Linux\bin\Release\net8.0\client.json" del "src\RemoteAdmin.Agent.Linux\bin\Release\net8.0\client.json"
start "Argus Agent" cmd /k dotnet run --project src\RemoteAdmin.Agent.Linux -c Release -- --server 127.0.0.1:4445 --psk demo-psk --name %COMPUTERNAME%

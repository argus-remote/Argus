' Installe le demarrage automatique du relais rathole.
Option Explicit

Dim shell, fso, folder, startup, lnk
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

folder = fso.GetParentFolderName(WScript.ScriptFullName)
startup = shell.SpecialFolders("Startup")

Set lnk = shell.CreateShortcut(startup & "\rathole-relay.lnk")
lnk.TargetPath = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\System32\wscript.exe"
lnk.Arguments = """" & folder & "\start-rathole-hidden.vbs"""
lnk.WorkingDirectory = folder
lnk.WindowStyle = 7
lnk.Description = "rathole relay for RemoteAdmin"
lnk.Save

WScript.Echo "Autostart installe : " & startup & "\rathole-relay.lnk"

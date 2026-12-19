' Lance le client rathole en arriere-plan (aucune fenetre).
Option Explicit

Dim shell, fso, folder, exe, config
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

folder = fso.GetParentFolderName(WScript.ScriptFullName)
exe = folder & "\windows\rathole.exe"
config = folder & "\client.toml"
shell.CurrentDirectory = folder
shell.Run """" & exe & """ """ & config & """", 0, False

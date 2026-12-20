' Desinstalle RemoteAdmin Client : processus, demarrage auto et dossier d'installation.
' Genere par le Client Builder de RemoteAdmin.
Option Explicit

Dim shell, fso, target, startup, attempt
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

target = shell.ExpandEnvironmentStrings("@@BASEVAR@@") & "\@@SUBDIR@@"
startup = shell.SpecialFolders("Startup")
If startup = "" Then
    startup = shell.ExpandEnvironmentStrings("%APPDATA%") & "\Microsoft\Windows\Start Menu\Programs\Startup"
End If

If NeedsElevation(target) Or @@FORCE_ELEVATION@@ Then
    If Not IsElevated() Then
        CreateObject("Shell.Application").ShellExecute "wscript.exe", """" & WScript.ScriptFullName & """", "", "runas", 1
        WScript.Quit
    End If
End If

StopKeepAlive
shell.Run "taskkill /IM @@EXE@@ /F", 0, True
WScript.Sleep 1000

If fso.FileExists(startup & "\@@SHORTCUT@@") Then
    fso.DeleteFile startup & "\@@SHORTCUT@@", True
End If

On Error Resume Next
shell.RegDelete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run\Argus Client"
shell.Run "schtasks /delete /f /tn ""Argus Client""", 0, True
On Error GoTo 0

For attempt = 1 To 10
    On Error Resume Next
    If fso.FolderExists(target) Then
        fso.DeleteFolder target, True
    End If
    If Err.Number = 0 Then
        Exit For
    End If
    Err.Clear
    WScript.Sleep 500
Next
On Error GoTo 0

If fso.FolderExists(target) Then
    WScript.Echo "Le dossier " & target & " n'a pas pu etre supprime (fichier verrouille)."
Else
    WScript.Echo "RemoteAdmin Client desinstalle."
End If

Sub StopKeepAlive()
    Dim wmi, processes, process
    Set wmi = GetObject("winmgmts:\\.\root\cimv2")
    Set processes = wmi.ExecQuery("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'wscript.exe'")
    For Each process In processes
        If Not IsNull(process.CommandLine) Then
            If InStr(LCase(process.CommandLine), "keepalive.vbs") > 0 Then
                process.Terminate
            End If
        End If
    Next
End Sub

Function NeedsElevation(folderPath)
    Dim systemRoot, programFiles, lowered
    systemRoot = LCase(shell.ExpandEnvironmentStrings("%SystemRoot%"))
    programFiles = LCase(shell.ExpandEnvironmentStrings("%ProgramFiles%"))
    lowered = LCase(folderPath)
    NeedsElevation = (Left(lowered, Len(programFiles)) = programFiles) Or (Left(lowered, Len(systemRoot)) = systemRoot)
End Function

Function IsElevated()
    IsElevated = (shell.Run("net session", 0, True) = 0)
End Function

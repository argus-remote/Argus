' Restaure la version precedente de l'agent (RemoteAdmin.Client.previous.exe).
' Genere par le Client Builder de RemoteAdmin.
Option Explicit

Dim shell, fso, target, exe, previous, keepAlive, attempt, copied
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

target = shell.ExpandEnvironmentStrings("@@BASEVAR@@") & "\@@SUBDIR@@"
exe = target & "\@@EXE@@"
previous = target & "\RemoteAdmin.Client.previous.exe"
keepAlive = target & "\keepalive.vbs"

If Not fso.FileExists(previous) Then
    WScript.Echo "Aucune version precedente disponible dans " & target
    WScript.Quit 1
End If

StopKeepAlive
shell.Run "taskkill /IM @@EXE@@ /F", 0, True
WScript.Sleep 1000

copied = False
For attempt = 1 To 5
    On Error Resume Next
    fso.CopyFile previous, exe, True
    If Err.Number = 0 Then
        copied = True
        Exit For
    End If
    Err.Clear
    WScript.Sleep 500
Next
On Error GoTo 0

If Not copied Then
    WScript.Echo "Echec de la restauration : le fichier est verrouille."
    WScript.Quit 1
End If

If fso.FileExists(keepAlive) Then
    shell.Run "wscript.exe """ & keepAlive & """", 0, False
End If

WScript.Echo "Version precedente restauree."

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

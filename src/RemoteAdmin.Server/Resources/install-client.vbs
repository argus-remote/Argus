' Installe RemoteAdmin Client et l'ajoute au demarrage de session.
' Genere par le Client Builder de RemoteAdmin.
Option Explicit

Dim shell, fso, folder, target, startup, wscriptExe, keepAlive, lnk, attempt
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

folder = fso.GetParentFolderName(WScript.ScriptFullName)
target = shell.ExpandEnvironmentStrings("@@BASEVAR@@") & "\@@SUBDIR@@"
startup = shell.SpecialFolders("Startup")
If startup = "" Then
    startup = shell.ExpandEnvironmentStrings("%APPDATA%") & "\Microsoft\Windows\Start Menu\Programs\Startup"
End If
wscriptExe = WscriptPath()
keepAlive = target & "\keepalive.vbs"

If NeedsElevation(target) Or @@FORCE_ELEVATION@@ Then
    If Not IsElevated() Then
        CreateObject("Shell.Application").ShellExecute wscriptExe, """" & WScript.ScriptFullName & """", folder, "runas", 1
        WScript.Quit
    End If
End If

StopKeepAlive
shell.Run "taskkill /IM @@EXE@@ /F", 0, True
WScript.Sleep 1000

If LCase(folder) <> LCase(target) Then
    If fso.FileExists(target & "\@@EXE@@") Then
        On Error Resume Next
        fso.CopyFile target & "\@@EXE@@", target & "\RemoteAdmin.Client.previous.exe", True
        On Error GoTo 0
    End If

    For attempt = 1 To 5
        On Error Resume Next
        CopyContents folder, target
        If Err.Number = 0 Then
            Exit For
        End If
        Err.Clear
        WScript.Sleep 1000
    Next
    On Error GoTo 0
End If

If Not fso.FileExists(target & "\RemoteAdmin.Client.exe") Then
    WScript.Echo "Echec de la copie du client vers " & target
    WScript.Quit 1
End If

If LCase("@@EXE@@") <> LCase("RemoteAdmin.Client.exe") Then
    On Error Resume Next
    fso.GetFile(target & "\RemoteAdmin.Client.exe").Name = "@@EXE@@"
    On Error GoTo 0
End If

@@HIDE_EXTRA@@@@AUTOSTART@@

@@WAIT_NETWORK@@@@START_DELAY@@shell.Run """" & wscriptExe & """" & " " & """" & keepAlive & """", 0, False

WScript.Echo "RemoteAdmin Client installe dans : " & target & vbCrLf & "Il demarre automatiquement a chaque ouverture de session."

Sub CopyContents(source, destination)
    Dim item, subFolder
    If Not fso.FolderExists(destination) Then
        fso.CreateFolder destination
    End If
    For Each item In fso.GetFolder(source).Files
        item.Copy destination & "\" & item.Name, True
    Next
    For Each subFolder In fso.GetFolder(source).SubFolders
        CopyContents subFolder.Path, destination & "\" & subFolder.Name
    Next
End Sub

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

' A 32-bit process sees SysWOW64 through System32: use Sysnative on 64-bit Windows.
Function WscriptPath()
    Dim systemRoot
    systemRoot = shell.ExpandEnvironmentStrings("%SystemRoot%")
    If fso.FolderExists(systemRoot & "\Sysnative") Then
        WscriptPath = systemRoot & "\Sysnative\wscript.exe"
    Else
        WscriptPath = systemRoot & "\System32\wscript.exe"
    End If
End Function

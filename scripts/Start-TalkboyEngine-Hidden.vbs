Set fso = CreateObject("Scripting.FileSystemObject")
scriptsDir = fso.GetParentFolderName(WScript.ScriptFullName)
rootDir = fso.GetParentFolderName(scriptsDir)
Set sh = CreateObject("WScript.Shell")
sh.CurrentDirectory = rootDir
Set wmi = GetObject("winmgmts:\\.\root\cimv2")

' Start TalkboyEngine.exe if not already running
Set procs = wmi.ExecQuery("Select * from Win32_Process Where Name = 'TalkboyEngine.exe'")
If procs.Count = 0 Then
    sh.Run """" & rootDir & "\bin\TalkboyEngine.exe""", 0, False
End If

' Resolve Node.js across standard locations or PATH
nodeExe = ""
If fso.FileExists("C:\Program Files\nodejs\node.exe") Then
    nodeExe = "C:\Program Files\nodejs\node.exe"
ElseIf fso.FileExists(sh.ExpandEnvironmentStrings("%LOCALAPPDATA%\Programs\nodejs\node.exe")) Then
    nodeExe = sh.ExpandEnvironmentStrings("%LOCALAPPDATA%\Programs\nodejs\node.exe")
Else
    nodeExe = "node.exe"
End If

' Start local AI daemon if not already running
Set nodeProcs = wmi.ExecQuery("Select * from Win32_Process Where CommandLine Like '%ai-daemon.mjs%'")
If nodeProcs.Count = 0 Then
    sh.CurrentDirectory = rootDir & "\scripts\ai-voice"
    sh.Run """" & nodeExe & """ --expose-gc --max-old-space-size=1536 """ & rootDir & "\scripts\ai-voice\ai-daemon.mjs""", 0, False
End If

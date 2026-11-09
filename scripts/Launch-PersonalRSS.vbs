Option Explicit

If WScript.Arguments.Count <> 2 Then WScript.Quit 1

Dim shell, files, powershell, supervisor, quote, command
Set shell = CreateObject("WScript.Shell")
Set files = CreateObject("Scripting.FileSystemObject")
powershell = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\System32\WindowsPowerShell\v1.0\powershell.exe"
supervisor = files.BuildPath(files.GetParentFolderName(WScript.ScriptFullName), "Watch-PersonalRSS.ps1")
quote = Chr(34)
command = quote & powershell & quote & " -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File " & _
    quote & supervisor & quote & " -WebRoot " & quote & WScript.Arguments(0) & quote & " -Port " & WScript.Arguments(1) & " -ScheduledLaunch"

' Keep the scheduled task running for the lifetime of the hidden watcher and forward its exit code.
WScript.Quit shell.Run(command, 0, True)

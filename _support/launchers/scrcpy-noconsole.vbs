Dim launcherDir
launcherDir = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)

Dim rootDir
rootDir = CreateObject("Scripting.FileSystemObject").GetAbsolutePathName(launcherDir & "\..\..")

Dim profileScript
profileScript = launcherDir & "\scrcpy-profile.ps1"

strCommand = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & profileScript & """ -RuntimeRoot """ & rootDir & """ -Profile hidden"

For Each Arg In WScript.Arguments
    strCommand = strCommand & " """ & replace(Arg, """", """""""""") & """"
Next

CreateObject("Wscript.Shell").Run strCommand, 0, false

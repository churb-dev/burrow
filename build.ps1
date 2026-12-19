# Builds BurrowSetup.exe: the installer, which is also the app it installs. Needs only what comes with Windows.
param([string]$Out = "$PSScriptRoot\BurrowSetup.exe", [string]$Extra = '', [string]$Main = 'Burrow.Program')
$ErrorActionPreference = 'Stop'
if (!(Test-Path "$PSScriptRoot\src\app.ico")) { & "$PSScriptRoot\make-icon.ps1" }
$files = @((Get-ChildItem "$PSScriptRoot\src\*.cs").FullName) + @($Extra | Where-Object { $_ })
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /platform:x64 /optimize /unsafe /codepage:65001 /main:$Main `
    /win32icon:"$PSScriptRoot\src\app.ico" /win32manifest:"$PSScriptRoot\src\app.manifest" `
    /reference:Microsoft.CSharp.dll /reference:System.Security.dll /out:"$Out" $files
if ($LASTEXITCODE) { throw 'Build failed' }

# Runs the checks that don't need a screen. Uses its own temporary data folder.
$ErrorActionPreference = 'Stop'
$dir = Join-Path $env:TEMP "burrow-tests-$PID"; New-Item -ItemType Directory $dir | Out-Null
try {
    & "$PSScriptRoot\build.ps1" -Out "$dir\tests.exe" -Extra "$PSScriptRoot\tests\Tests.cs" -Main 'Burrow.Tests'
    $env:BURROW_DATA = "$dir\data"; $env:BURROW_TEST_EPIC = "$dir\epic"; New-Item -ItemType Directory "$dir\data" | Out-Null
    $p = Start-Process "$dir\tests.exe" "`"$dir\log.txt`"" -PassThru -Wait
    Get-Content "$dir\log.txt" -Encoding UTF8
    if ($p.ExitCode) { throw "$($p.ExitCode) failed" } else { 'All passed' }
}
finally { Remove-Item Env:BURROW_DATA, Env:BURROW_TEST_EPIC -ErrorAction Ignore; Remove-Item $dir -Recurse -Force }

# Installs quietly as a fresh download would, checks it, then removes it and checks nothing is left.
$app = "$env:LOCALAPPDATA\Programs\Burrow"; $data = "$env:LOCALAPPDATA\Burrow"
if ((Test-Path $app) -or (Test-Path $data)) { throw 'Burrow is already installed here. Not touching it.' }
$dl = Join-Path $env:TEMP "burrow dl $PID"; New-Item -ItemType Directory $dl | Out-Null; $setup = "$dl\BurrowSetup (1).exe"
Copy-Item "$(Split-Path $PSScriptRoot)\BurrowSetup.exe" $setup; Set-Content $setup -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3"
function Run($exe, $a) { $i = New-Object Diagnostics.ProcessStartInfo $exe, $a; $i.UseShellExecute = $false; $p = [Diagnostics.Process]::Start($i); if (!$p.WaitForExit(30000)) { $p.Kill(); 'TIMED OUT' }; "exit $($p.ExitCode)" }
function State { "app=$(Test-Path "$app\Burrow.exe") data=$(Test-Path $data) startup=$([bool](Get-ItemProperty HKCU:\Software\Microsoft\Windows\CurrentVersion\Run).Burrow) listed=$(Test-Path HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Burrow) shortcut=$(Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Burrow.lnk")" }
"before:    $(State)"; "install:   $(Run $setup '/install /quiet')"; "installed: $(State)"
"download tag on installed app: $([bool](Get-Item "$app\Burrow.exe" -Stream Zone.Identifier -ErrorAction Ignore))"
"again:     $(Run $setup '/install /quiet')"
"uninstall: $(Run "$app\Burrow.exe" '/uninstall /quiet /all')"; Start-Sleep 6; "after:     $(State) folder=$(Test-Path $app)"
Remove-Item $dl -Recurse -Force

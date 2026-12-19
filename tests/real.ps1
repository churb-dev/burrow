# Uses the real clipboard (and puts it back) and a pretend game. Takes about five minutes.
$root = Split-Path $PSScriptRoot; $data = "$PSScriptRoot\data"; $shots = "$PSScriptRoot\shots"; $exe = "$root\BurrowSetup.exe"
Remove-Item $data -Recurse -Force -ErrorAction Ignore; New-Item -ItemType Directory $data, $shots -Force | Out-Null; $env:BURROW_DATA = $data
. "$PSScriptRoot\ui.ps1"; Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$C = [Windows.Forms.Clipboard]; $msg = [W]::RegisterWindowMessage('Burrow.Tell')
function Tell($n) { [void][W]::PostMessage([W]::FindWindow([NullString]::Value, 'Burrow background test'), $msg, [IntPtr]$n, [IntPtr]::Zero) }
function Check($what, $ok) { $(if ($ok) { 'ok    ' } else { 'FAIL  ' }) + $what }
$mine = New-Object Windows.Forms.DataObject; $had = $C::GetDataObject()
foreach ($f in 'UnicodeText', 'FileDrop', 'Bitmap', 'HTML Format', 'Rich Text Format') { if ($had -and $had.GetDataPresent($f, $false)) { $mine.SetData($f, $had.GetData($f)) } }

$game = "$data\pretend\Pretend.exe"; New-Item -ItemType Directory (Split-Path $game) | Out-Null
Add-Type -OutputAssembly $game -OutputType WindowsApplication -ReferencedAssemblies System.Windows.Forms 'class P{[System.STAThread]static void Main(){var f=new System.Windows.Forms.Form();f.Text="Pretend game";f.Width=300;f.Height=120;System.Windows.Forms.Application.Run(f);}}'
[IO.File]::WriteAllText("$data\custom.tsv", "$game`tPretend Game`r`n")

$a = Start-Process $exe '/agent' -PassThru; [void](Wait-Window 'Burrow background test'); Start-Sleep 1
try {
    $C::SetText("Meet at 7, bring the controller and the long HDMI cable"); Start-Sleep -Milliseconds 400
    $C::SetText("def extract(path):`n    with open(path) as f:`n        return f.read()`n`nprint(extract('notes.txt'))"); Start-Sleep -Milliseconds 400
    $list = New-Object Collections.Specialized.StringCollection; $list.AddRange([string[]]("$root\build.ps1", "$root\make-icon.ps1")); $C::SetFileDropList($list); Start-Sleep -Milliseconds 400
    $bmp = New-Object Drawing.Bitmap 1600, 900; $g = [Drawing.Graphics]::FromImage($bmp); $g.Clear([Drawing.Color]::SteelBlue); $g.FillEllipse([Drawing.Brushes]::Gold, 500, 150, 600, 600); $g.Dispose(); $C::SetImage($bmp); Start-Sleep 1
    $C::SetText('xK9#mP2$vLq'); Start-Sleep -Milliseconds 400
    $secret = New-Object Windows.Forms.DataObject; $secret.SetText('from a password manager'); $secret.SetData('ExcludeClipboardContentFromMonitorProcessing', (New-Object IO.MemoryStream (, [byte[]](1, 0, 0, 0)))); $C::SetDataObject($secret, $true); Start-Sleep -Milliseconds 400
    $C::SetText("https://store.steampowered.com/app/1557740/ROUNDS/"); Start-Sleep -Milliseconds 400
    $t = [Diagnostics.Stopwatch]::StartNew(); Tell 1; $h = Wait-Window 'Burrow Clipboard test'; "clipboard overlay after $($t.ElapsedMilliseconds) ms"
    Start-Sleep 1; [W]::Shot($h, "$shots\clipboard.png")
    [W]::Click($h, 100, 400); Start-Sleep 1
    Check 'clicking an old copy puts it back' ($C::GetText() -like 'def extract*')
    Check 'the overlay closes itself' ([W]::FindWindow([NullString]::Value, 'Burrow Clipboard test') -eq [IntPtr]::Zero)
    Start-Sleep 4
    $raw = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes("$data\clipboard.bin"))
    Check 'saved copies are encrypted' ($raw -notmatch 'HDMI|steampowered')

    $p = Start-Process $game -PassThru; Start-Sleep 5
    Check 'game noticed' ((Get-Content "$data\open.tsv") -match 'Pretend Game')
    Start-Sleep 70; $a.Refresh(); "agent while a game runs: total cpu so far $([int]$a.TotalProcessorTime.TotalMilliseconds) ms"
    $p.CloseMainWindow() | Out-Null; Start-Sleep 8; $p = Start-Process $game -PassThru; Start-Sleep 10; $p.CloseMainWindow() | Out-Null
    Start-Sleep 2; Check 'quick reopen is one session' (@((Get-Content "$data\open.tsv") -match 'Pretend Game').Count -eq 1)
    Start-Sleep 126
    $s = @((Get-Content "$data\sessions.tsv") -match 'Pretend Game')[0] -split "`t"; Check "session saved: $($s[2]) s counted, about 85 expected, $($s[3]) s on screen" ([math]::Abs([int]$s[2] - 85) -le 4)

    $p = Start-Process $game -PassThru; Start-Sleep 3
    $a.Kill(); $a.WaitForExit(); $a = Start-Process $exe '/agent' -PassThru; [void](Wait-Window 'Burrow background test'); Start-Sleep 2
    Check 'after a crash it picks the open game up again' ((Get-Content "$data\open.tsv") -match 'Pretend Game')
    Tell 1; $h = Wait-Window 'Burrow Clipboard test'; Start-Sleep 1; [W]::Shot($h, "$shots\clipboard-after.png"); Tell 1; Start-Sleep 1
    Check 'the same shortcut closes it' ([W]::FindWindow([NullString]::Value, 'Burrow Clipboard test') -eq [IntPtr]::Zero)
    $p.CloseMainWindow() | Out-Null; Start-Sleep 1
    $a.Refresh(); "agent after all that: private memory $([int]($a.PrivateMemorySize64/1MB)) MB"
}
finally {
    if ($p -and !$p.HasExited) { $p.Kill() }
    Tell 5; if (!$a.WaitForExit(5000)) { $a.Kill() }
    if ($mine.GetFormats().Count) { $C::SetDataObject($mine, $true) } else { $C::Clear() }
}

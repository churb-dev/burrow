# Publishes BurrowSetup.exe as a new release, with your VirusTotal screenshot under it.
# People download new versions from the releases page.
#
#   1. Raise the version in src\AssemblyInfo.cs and run .\build.ps1
#   2. Upload BurrowSetup.exe to https://www.virustotal.com and take a screenshot of the result
#   3. .\publish.ps1 -Scan "C:\path\to\screenshot.png" -Notes "What changed"
#
# Add -Preview to see the release text without publishing anything.
param(
    [Parameter(Mandatory)][string]$Scan,
    [Parameter(Mandatory)][string]$Notes,
    [switch]$Preview
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
function Invoke-Checked { & $args[0] $args[1..($args.Count - 1)]; if ($LASTEXITCODE) { throw "Failed: $($args -join ' ')" } }

$exe = Join-Path $PSScriptRoot 'BurrowSetup.exe'
if (-not (Test-Path $exe)) { throw 'BurrowSetup.exe is missing. Run .\build.ps1 first.' }
if (-not (Test-Path $Scan)) { throw "Can't find the screenshot: $Scan" }
$type = [IO.Path]::GetExtension($Scan).ToLower()
if ($type -notin '.png', '.jpg', '.jpeg') { throw 'The screenshot must be a .png or .jpg file.' }
$newest = Get-ChildItem src -File | Sort-Object LastWriteTime | Select-Object -Last 1
if ($newest.LastWriteTime -gt (Get-Item $exe).LastWriteTime) { throw "$($newest.Name) changed after the last build. Run .\build.ps1 and scan the new file." }

$v = [version](Get-Item $exe).VersionInfo.FileVersion
$tag = "v$($v.Major).$($v.Minor)"
$hash = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLower()
$repo = (Invoke-Checked gh repo view --json 'nameWithOwner,visibility' | ConvertFrom-Json)
$name = $repo.nameWithOwner
$tags = @(Invoke-Checked gh release list --limit 100 --json tagName | ConvertFrom-Json | ForEach-Object { $_ } | ForEach-Object tagName)
if ($tags -contains $tag) { throw "$tag is already published. Raise the version in src\AssemblyInfo.cs, then build and scan again." }

$picture = "docs/virustotal/$tag$type"
$report = "https://www.virustotal.com/gui/file/$hash"
$body = @"
$Notes

### VirusTotal scan

[![VirusTotal result for BurrowSetup.exe $tag](https://github.com/$name/raw/main/$picture)]($report)

[See the live report]($report). It's for this exact file, so you can check the picture against it.

SHA-256: ``$hash``
"@
if ($Preview) { "--- $name $tag"; $body; return }
if ($repo.visibility -ne 'PUBLIC') { throw "The repo is private, so nobody could download this. Make it public first:  gh repo edit $name --visibility public --accept-visibility-change-consequences" }

New-Item -ItemType Directory -Force docs\virustotal | Out-Null
Copy-Item $Scan $picture -Force
$readme = [IO.File]::ReadAllText("$PSScriptRoot\README.md")
$block = "<!-- scan -->`n[![VirusTotal result for $tag]($picture)]($report)`n`n$tag, [live report]($report)`n<!-- /scan -->"
$readme = [regex]::Replace($readme, '(?s)<!-- scan -->.*?<!-- /scan -->', [Text.RegularExpressions.MatchEvaluator] { $block })
[IO.File]::WriteAllText("$PSScriptRoot\README.md", $readme)

# GitHub's no-reply address keeps your real email out of the public history.
$me = Invoke-Checked gh api user | ConvertFrom-Json
Invoke-Checked git add -A
Invoke-Checked git -c "user.name=$($me.login)" -c "user.email=$($me.id)+$($me.login)@users.noreply.github.com" commit -m "Release $tag"
Invoke-Checked git push origin main

# A draft stays invisible until the upload is complete and checked.
$file = New-TemporaryFile
try {
    [IO.File]::WriteAllText($file, $body)
    Invoke-Checked gh release create $tag $exe --draft --target main --title "Burrow $($tag.TrimStart('v'))" --notes-file $file
} finally { Remove-Item $file }
$asset = (Invoke-Checked gh release view $tag --json assets | ConvertFrom-Json).assets | Where-Object name -eq 'BurrowSetup.exe'
if ($asset.digest -ne "sha256:$hash") { throw "The upload doesn't match your file, so $tag was left as a draft. Delete the draft on GitHub and try again." }
Invoke-Checked gh release edit $tag --draft=false --latest
"Published: https://github.com/$name/releases/tag/$tag"

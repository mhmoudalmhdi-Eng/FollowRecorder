# Tests, publishes and packs Follow Recorder into dist\
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = (Select-String -Path src\FollowRecorder\FollowRecorder.csproj -Pattern '<Version>(.+)</Version>').Matches[0].Groups[1].Value
function Invoke-Step([string]$name, [scriptblock]$step) { Write-Host "== $name"; & $step; if ($LASTEXITCODE -ne 0) { throw "$name failed" } }

# The version lives in the csproj only; the manifest must agree (it is checked, not guessed).
$manifest = (Select-String -Path src\FollowRecorder\app.manifest -Pattern 'assemblyIdentity version="([^"]+)"').Matches[0].Groups[1].Value
if ($manifest -ne "$version.0") { throw "app.manifest says $manifest, the csproj says $version" }

Invoke-Step 'Core tests' { dotnet run --project tests\FollowCore.Tests -c Release }
foreach ($old in 'publish', 'dist') { if (Test-Path $old) { Remove-Item $old -Recurse -Force } }
Invoke-Step 'Publish' { dotnet publish src\FollowRecorder -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:DebugType=none -o publish -v q }
foreach ($needed in 'FollowRecorder.exe') { if (-not (Test-Path "publish\$needed")) { throw "$needed is missing" } }
Get-ChildItem publish\runtimes -Directory | Where-Object Name -ne 'win-x64' | Remove-Item -Recurse -Force
if (-not (Test-Path publish\runtimes\win-x64\whisper.dll)) { throw 'whisper.dll is missing' }
Remove-Item publish\createdump.exe -ErrorAction SilentlyContinue
Get-ChildItem publish -Filter '*.pdb' | Remove-Item -Force -ErrorAction SilentlyContinue
Copy-Item README-ar.txt, THIRD-PARTY-NOTICES.txt publish

New-Item -ItemType Directory dist | Out-Null
$notes = "docs\RELEASE-NOTES-$version.md"
if (Test-Path $notes) { Copy-Item $notes dist } else { Write-Host "No release notes: $notes" }
$guide = "docs\FollowRecorder-$version-Guide-ar.pdf"
if (Test-Path $guide) { Copy-Item $guide dist } else { Write-Host "No guide for this version: $guide" }
$video = "docs\FollowRecorder-$version-Tutorial-en.mp4"   # not in Git; BUILD.txt says how to make it
if (Test-Path $video) { Copy-Item $video dist } else { Write-Host "No tutorial video: $video" }
$zip = "dist\FollowRecorder-$version-Windows-x64.zip"
Write-Host '== ZIP'
# Entry names with '/' (ZipFile.CreateFromDirectory in Windows PowerShell 5.1 writes '\', which other unzip tools misread).
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = (Resolve-Path publish).Path
$archive = [IO.Compression.ZipFile]::Open("$PSScriptRoot\$zip", 'Create')
try {
    Get-ChildItem publish -Recurse -File | ForEach-Object {
        $name = $_.FullName.Substring($root.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $name, 'Optimal') | Out-Null
    }
} finally { $archive.Dispose() }
# The source as committed (git archive: no bin, obj, publish or dist). Uncommitted changes are not in it.
if (Get-Command git -ErrorAction SilentlyContinue) {
    if (git status --porcelain) { Write-Host 'Warning: uncommitted changes are not in the source ZIP.' }
    Invoke-Step 'Source ZIP' { git archive --format=zip --prefix="FollowRecorder-$version/" -o "dist\FollowRecorder-$version-source.zip" HEAD }
} else { Write-Host 'git not found: no source ZIP.' }
$inno = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
if (Test-Path $inno) { Invoke-Step 'Installer' { & $inno /Q "/DVersion=$version" installer.iss } } else { Write-Host 'Inno Setup 6 not found: no installer.' }
# Optional signing: set FOLLOWRECORDER_SIGN_THUMBPRINT to the thumbprint of your own code-signing
# certificate (in the Windows certificate store). Without it the files are built unsigned.
$thumb = $env:FOLLOWRECORDER_SIGN_THUMBPRINT
if ($thumb) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if (-not $signtool) { throw 'signtool.exe not found (Windows SDK)' }
    Get-ChildItem dist -Filter '*.exe' | ForEach-Object { Invoke-Step "Sign $($_.Name)" { & $signtool.FullName sign /sha1 $thumb /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $_.FullName } }
} else { Write-Host 'Not signed (FOLLOWRECORDER_SIGN_THUMBPRINT is not set).' }
Get-ChildItem dist -File | ForEach-Object { "$((Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower())  $($_.Name)" } | Set-Content dist\SHA256.txt -Encoding ascii
Get-ChildItem dist | Format-Table Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }

# Packs one edition's build into a zip and builds the web installer that downloads it. It publishes nothing.
#   .\installer\release.ps1 -Edition 3d            (3d, 2d, png or all; add -Offline for a full offline installer too)
# The name and version come from installer\editions.json. The zip is expected on a GitHub release tagged
# <edition>-v<version>; -BaseUrl points it somewhere else.
param(
    [Parameter(Mandatory = $true)][ValidateSet("3d", "2d", "png", "all")][string]$Edition,
    [string]$BaseUrl,
    [switch]$Offline
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$info = (Get-Content (Join-Path $PSScriptRoot "editions.json") -Raw | ConvertFrom-Json).$Edition
$Version = $info.version
$file = $info.file
$tag = "$Edition-v$Version"
if (-not $BaseUrl) { $BaseUrl = "https://github.com/billmengg/Mystic/releases/download/$tag" }

$app = Join-Path $root "build\Mystic-$Edition"
$marker = Join-Path $app "edition.json"
if (-not (Test-Path (Join-Path $app "Mystic.exe")) -or -not (Test-Path $marker)) {
    throw "Build this edition first (Unity: Mystic > Build). No finished build in $app"
}
$built = Get-Content $marker -Raw | ConvertFrom-Json
if ($built.edition -ne $Edition -or $built.version -ne $Version) {
    throw "$app holds $($built.edition) $($built.version), but editions.json says $Edition $Version. Build it again."
}
$tracking = $Edition -ne "png"   # Mystic PNG has no webcam tracker
if ($tracking -and -not (Test-Path (Join-Path $app "Tracker\tracker.exe"))) { throw "$app\Tracker\tracker.exe is missing." }

# Unity's Burst debug symbols are for crash debugging only ("DoNotShip").
Get-ChildItem $app -Directory -Filter "*_DoNotShip" | Remove-Item -Recurse -Force

# Third-party licenses: everything shipped in the app and the packaged tracker.
$lic = Join-Path $app "Licenses"
if (Test-Path $lic) { Remove-Item $lic -Recurse -Force }
New-Item -ItemType Directory $lic | Out-Null
$pkgs = Join-Path $root "app\Library\PackageCache"
$sources = [ordered]@{
    "UniVRM-and-MToon (MIT).txt"     = Join-Path $root "app\Assets\Mystic\Shaders\MysticToon\LICENSE-UniVRM.txt"
    "KlakSpout (Unlicense).txt"      = Join-Path $pkgs "jp.keijiro.klak.spout\LICENSE"
    "Newtonsoft.Json (MIT).txt"      = Join-Path $pkgs "com.unity.nuget.newtonsoft-json\LICENSE.md"
}
if ($tracking) {
    $sources["Python (PSF).txt"] = Join-Path ((Get-Content (Join-Path $root "tracker\.venv\pyvenv.cfg") | Where-Object { $_ -match '^home\s*=' }) -replace '^home\s*=\s*', '') "LICENSE.txt"
}
foreach ($name in $sources.Keys) {
    if (-not (Test-Path $sources[$name])) { throw "License file missing: $($sources[$name])" }
    Copy-Item $sources[$name] (Join-Path $lic $name)
}
# Python packages in the tracker (build tools such as pip and PyInstaller itself are not shipped).
$buildOnly = "pip", "setuptools", "pyinstaller", "pyinstaller_hooks_contrib", "altgraph", "pefile", "pywin32_ctypes"
$packages = if ($tracking) { Get-ChildItem (Join-Path $root "tracker\.venv\Lib\site-packages") -Directory -Filter "*.dist-info" } else { @() }
$packages | ForEach-Object {
    $pkg = $_.Name -replace '-[^-]+\.dist-info$', ''
    if ($buildOnly -contains $pkg.ToLowerInvariant()) { return }
    Get-ChildItem $_.FullName -Recurse -File | Where-Object { $_.Name -match '^(LICEN[CS]E|COPYING|NOTICE)' } | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $lic "$pkg - $($_.Name -replace '\.(txt|md)$', '').txt")
    }
}
$notice = @"
Mystic includes third-party software. Each component's license is in this folder:
Unity runtime (Unity Technologies), UniVRM/UniGLTF/MToon (VRM Consortium, MIT), KlakSpout (Keijiro Takahashi, Unlicense),
Newtonsoft.Json (James Newton-King, MIT), and in Tracker\: Python (PSF), MediaPipe (Google, Apache 2.0),
OpenCV (Apache 2.0; its bundled components are listed in its LICENSE-3RD-PARTY file), NumPy, matplotlib, Pillow and
their dependencies. The Python license also covers OpenSSL, libffi, Tcl/Tk and the other libraries bundled with Python.
"@
if (-not $tracking) {
    $notice = "Mystic PNG includes third-party software. Each component's license is in this folder: Unity runtime (Unity`n" +
        "Technologies), UniVRM/UniGLTF/MToon (VRM Consortium, MIT), KlakSpout (Keijiro Takahashi, Unlicense) and`n" +
        "Newtonsoft.Json (James Newton-King, MIT)."
}
$notice | Set-Content (Join-Path $lic "README.txt") -Encoding utf8
"licenses: $((Get-ChildItem $lic).Count) files"

$outDir = Join-Path $root "build\release"
New-Item -ItemType Directory -Force $outDir | Out-Null
$zip = Join-Path $outDir "$file-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip }

# tar (bsdtar, built into Windows 10+) writes zip much faster than Compress-Archive.
Push-Location $app
try { & "$env:SystemRoot\System32\tar.exe" -a -c -f $zip * ; if ($LASTEXITCODE -ne 0) { throw "tar failed" } }
finally { Pop-Location }

$hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$url = "$($BaseUrl.TrimEnd('/'))/$file-$Version.zip"
"zip:    $zip ($([math]::Round((Get-Item $zip).Length / 1MB)) MB)"
"sha256: $hash"
"url:    $url"

$iscc = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"
$defines = @("/DAppName=$($info.name)", "/DFileName=$file", "/DAppGuid=$($info.appId)", "/DAppVersion=$Version")
if (-not $tracking) { $defines += "/DNoNetwork" }   # no firewall rule: Mystic PNG listens on no port
& $iscc $defines "/DPayloadUrl=$url" "/DPayloadSha256=$hash" (Join-Path $PSScriptRoot "MysticWeb.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed" }
"installer: $(Join-Path $root "build\installer\${file}WebSetup-$Version.exe")"
if ($Offline) {
    & $iscc $defines "/DBuildDir=$app" (Join-Path $PSScriptRoot "Mystic.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (offline installer)" }
    "offline:   $(Join-Path $root "build\installer\${file}Setup-$Version.exe")"
}
""
"To publish: create a GitHub release with the tag $tag and upload $zip before sharing the installer."
if ($Edition -eq "all") { "Leave 'Set as the latest release' ticked: the README's latest link is the combined edition." }
else { "Untick 'Set as the latest release', so the latest link stays on the combined edition." }

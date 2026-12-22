# Builds and downloads everything LiveBackdrop bundles into ./redist:
#   LiveBackdropCam64.dll / LiveBackdropCam32.dll  - our virtual camera (built from native/)
#   go2rtc.exe                                      - Wyze streaming (MIT, github.com/AlexxIT/go2rtc)
#   ffmpeg.exe                                      - video decoding (GPL, gyan.dev "essentials" build)
#   gwell-proxy.exe                                 - Wyze Cam OG / Window Cam streaming (AGPL-3.0,
#                                                     github.com/IDisposable/docker-wyze-bridge), built with Go 1.27
#                                                     from a pinned commit
# Every download is checked against a published SHA-256. Run from the repo root
# in a Developer PowerShell (needs CMake and the MSVC C++ tools).
param(
    [string]$Go2RtcVersion = 'v1.11.0',
    [string]$GwellCommit = '0228bba721bc2c6ce1a7d3710408109425ce2ac5',
    [switch]$SkipNative
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$redist = Join-Path $root 'redist'
$work = Join-Path $root 'build\redist-work'
New-Item -ItemType Directory -Force $redist, $work | Out-Null

function Assert-Hash($path, $expected) {
    $actual = (Get-FileHash $path -Algorithm SHA256).Hash.ToLower()
    if ($actual -ne $expected.ToLower()) { throw "SHA-256 mismatch for $(Split-Path -Leaf $path): expected $expected, got $actual" }
}

# --- Virtual camera driver -------------------------------------------------
if (-not $SkipNative) {
    $src = Join-Path $root 'native\LiveBackdropCam'
    foreach ($arch in @(@{A='x64'; D='build64'}, @{A='Win32'; D='build32'})) {
        $b = Join-Path $work $arch.D
        cmake -S $src -B $b -A $arch.A | Out-Host
        cmake --build $b --config Release | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Native build failed ($($arch.A))" }
    }
    Copy-Item (Join-Path $work 'build64\Release\LiveBackdropCam64.dll') $redist -Force
    Copy-Item (Join-Path $work 'build32\Release\LiveBackdropCam32.dll') $redist -Force
}

function Find-Exe([string]$dir, [string]$pattern, [string]$zip) {
    $hit = Get-ChildItem $dir -Recurse -File -Filter $pattern | Select-Object -First 1
    if ($hit) { return $hit.FullName }
    Write-Host "Archive entries in ${zip}:"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($zip)
    try { $z.Entries | ForEach-Object { Write-Host "  $($_.FullName) ($($_.Length) bytes)" } } finally { $z.Dispose() }
    Write-Host "Extracted files:"; Get-ChildItem $dir -Recurse -File | ForEach-Object { Write-Host "  $($_.FullName)" }
    throw "$pattern missing after extraction (antivirus quarantine?)"
}

# --- gwell-proxy -------------------------------------------------------------
$gw = Join-Path $work 'gwell'
if (Test-Path $gw) { Remove-Item -Recurse -Force $gw }
git init -q $gw
git -C $gw fetch -q --depth 1 https://github.com/IDisposable/docker-wyze-bridge $GwellCommit
git -C $gw -c advice.detachedHead=false checkout -q FETCH_HEAD
if ((git -C $gw rev-parse HEAD) -ne $GwellCommit) { throw "gwell-proxy: wrong commit" }
$env:CGO_ENABLED = '0'; $env:GOOS = 'windows'; $env:GOARCH = 'amd64'
Push-Location $gw
try {
    go build -trimpath -ldflags "-s -w" -o (Join-Path $redist 'gwell-proxy.exe') ./cmd/gwell-proxy
    if ($LASTEXITCODE -ne 0) { throw "gwell-proxy build failed" }
} finally { Pop-Location; Remove-Item Env:GOOS, Env:GOARCH, Env:CGO_ENABLED }

# --- go2rtc ------------------------------------------------------------------
$release = Invoke-RestMethod "https://api.github.com/repos/AlexxIT/go2rtc/releases/tags/$Go2RtcVersion" -Headers $(if ($env:GITHUB_TOKEN) { @{Authorization = "Bearer $env:GITHUB_TOKEN"} } else { @{} })
$asset = $release.assets | Where-Object name -eq 'go2rtc_win64.zip'
if (-not $asset) { throw "go2rtc_win64.zip not found in $Go2RtcVersion" }
if (-not $asset.digest -or -not $asset.digest.StartsWith('sha256:')) { throw "GitHub reports no SHA-256 digest for go2rtc_win64.zip" }
$zip = Join-Path $work 'go2rtc_win64.zip'
Invoke-WebRequest $asset.browser_download_url -OutFile $zip
Assert-Hash $zip $asset.digest.Substring(7)
Expand-Archive $zip (Join-Path $work 'go2rtc') -Force
Copy-Item (Find-Exe (Join-Path $work 'go2rtc') 'go2rtc*.exe' $zip) (Join-Path $redist 'go2rtc.exe') -Force

# --- ffmpeg ------------------------------------------------------------------
$ffUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$ffZip = Join-Path $work 'ffmpeg.zip'
Invoke-WebRequest $ffUrl -OutFile $ffZip
$ffHash = (Invoke-WebRequest "$ffUrl.sha256").Content.ToString().Trim().Split(' ')[0]
Assert-Hash $ffZip $ffHash
Expand-Archive $ffZip (Join-Path $work 'ffmpeg') -Force
Copy-Item (Find-Exe (Join-Path $work 'ffmpeg') 'ffmpeg.exe' $ffZip) $redist -Force

Get-ChildItem $redist | Format-Table Name, Length

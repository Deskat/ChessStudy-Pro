$ErrorActionPreference = "Stop"

$releaseUrl = "https://github.com/official-stockfish/Stockfish/releases/download/sf_19/stockfish-windows-x86-64-universal.zip"
$expectedSha256 = "3c8bf1f9ea66a09350a40df4f632288285ac206d99f33ab5842c408fc30b48a7"
$projectRoot = Split-Path -Parent $PSScriptRoot
$target = Join-Path $projectRoot "ChessStudyPro.Native\Stockfish"
$temp = Join-Path $env:TEMP "ChessStudyPro-Stockfish19"
$archive = Join-Path $temp "stockfish19.zip"

New-Item -ItemType Directory -Force -Path $temp, $target | Out-Null
Write-Host "Downloading official Stockfish 19 for Windows..."
Invoke-WebRequest -Uri $releaseUrl -OutFile $archive

$actual = (Get-FileHash -Path $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $expectedSha256) {
    throw "SHA-256 mismatch. Downloaded archive was not installed."
}

$extract = Join-Path $temp "extract"
Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
Expand-Archive -Path $archive -DestinationPath $extract -Force

$engine = Get-ChildItem -Path $extract -Filter "*.exe" -Recurse |
    Where-Object { $_.Name -match "^stockfish.*\.exe$" } |
    Select-Object -First 1

if (-not $engine) {
    throw "Could not find Stockfish executable in the official archive."
}

Copy-Item $engine.FullName (Join-Path $target "stockfish.exe") -Force
Get-ChildItem -Path $extract -Filter "*.nnue" -Recurse |
    Copy-Item -Destination $target -Force

Write-Host "Stockfish 19 installed in: $target"

param(
    [string]$Version = "1.2.1",
    [switch]$SkipTests,
    [switch]$SkipCoat
)

$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$MainProjectFile = Join-Path $RepoRoot "minK\minK.csproj"
$CoatProjectFile = Join-Path $RepoRoot "minK.Coat\minK.Coat.csproj"
$ChatProjectFile = Join-Path $RepoRoot "minK.Chat\minK.Chat.csproj"
$SolutionFile = Join-Path $RepoRoot "minK.sln"

$MainStagingDir = Join-Path $PSScriptRoot "staging\win-x64"
$CoatStagingDir = Join-Path $PSScriptRoot "staging\coat-win-x64"
$IsccOutStagingDir = Join-Path $PSScriptRoot "staging\out"
$DistDir = Join-Path $RepoRoot "dist"

$MainIssFile = Join-Path $PSScriptRoot "minK.iss"
$CoatIssFile = Join-Path $PSScriptRoot "minK-COAT.iss"

Write-Host "==> [1/5] Locating Inno Setup 6 compiler (ISCC.exe)..." -ForegroundColor Cyan
$IsccCandidates = @(
    @(
        (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { $_ -and (Test-Path $_) }
)

if (-not $IsccCandidates -or $IsccCandidates.Count -eq 0) {
    throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install --id JRSoftware.InnoSetup -e --scope user"
}
$IsccExe = $IsccCandidates[0]
Write-Host "    Found ISCC: $IsccExe" -ForegroundColor Gray

if (-not $SkipTests) {
    Write-Host "==> [2/5] Running unit test suite..." -ForegroundColor Cyan
    dotnet test $SolutionFile -c Release --nologo -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { throw "Unit tests failed." }
} else {
    Write-Host "==> [2/5] Skipping unit tests (-SkipTests)." -ForegroundColor Yellow
}

New-Item -ItemType Directory -Path $DistDir -Force | Out-Null

Write-Host "==> [3/5] Publishing self-contained minK win-x64 payload..." -ForegroundColor Cyan
if (Test-Path $MainStagingDir) {
    Remove-Item $MainStagingDir -Recurse -Force
}
New-Item -ItemType Directory -Path $MainStagingDir -Force | Out-Null

dotnet publish $MainProjectFile `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -p:NuGetAudit=false `
    -o $MainStagingDir

if ($LASTEXITCODE -ne 0) { throw "dotnet publish (minK) failed." }

# Ensure POSIX LF line endings on Git Bash CLI shim
$ShShim = Join-Path $PSScriptRoot "bin\mink"
$ShContent = [System.IO.File]::ReadAllText($ShShim).Replace("`r`n", "`n")
[System.IO.File]::WriteAllText($ShShim, $ShContent, (New-Object System.Text.UTF8Encoding($false)))

Write-Host "==> [4/5] Compiling minK Windows installer package..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path $IsccOutStagingDir -Force | Out-Null
& $IsccExe "/DMyAppVersion=$Version" "/DPublishDir=$MainStagingDir" "/DOutputDirectory=$IsccOutStagingDir" $MainIssFile
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation (minK) failed." }
Move-Item -Path (Join-Path $IsccOutStagingDir "minK-Setup-$Version-win-x64.exe") -Destination (Join-Path $DistDir "minK-Setup-$Version-win-x64.exe") -Force

$BuiltFiles = @("minK-Setup-$Version-win-x64.exe")

if (-not $SkipCoat) {
    Write-Host "==> [5/5] Publishing & compiling minK COAT + minK Chat companion installer..." -ForegroundColor Cyan
    if (Test-Path $CoatStagingDir) {
        Remove-Item $CoatStagingDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $CoatStagingDir -Force | Out-Null

    dotnet publish $ChatProjectFile `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:NuGetAudit=false `
        -o $CoatStagingDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (minK.Chat) failed." }

    dotnet publish $CoatProjectFile `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:NuGetAudit=false `
        -o $CoatStagingDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish (minK.Coat) failed." }

    & $IsccExe "/DMyAppVersion=$Version" "/DPublishDir=$CoatStagingDir" "/DOutputDirectory=$IsccOutStagingDir" $CoatIssFile
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation (minK COAT) failed." }
    Move-Item -Path (Join-Path $IsccOutStagingDir "minK-COAT-Setup-$Version-win-x64.exe") -Destination (Join-Path $DistDir "minK-COAT-Setup-$Version-win-x64.exe") -Force

    $BuiltFiles += "minK-COAT-Setup-$Version-win-x64.exe"
}

$SumsLines = @()
foreach ($FileName in $BuiltFiles) {
    $FullFile = Join-Path $DistDir $FileName
    $Hash = (Get-FileHash -Path $FullFile -Algorithm SHA256).Hash.ToLowerInvariant()
    $SizeMb = [Math]::Round((Get-Item $FullFile).Length / 1MB, 2)
    $SumsLines += "$Hash  $FileName"
    Write-Host "SUCCESS: Built -> $FullFile ($SizeMb MB)" -ForegroundColor Green
}

$SumsPath = Join-Path $DistDir "SHA256SUMS.txt"
[System.IO.File]::WriteAllText($SumsPath, (($SumsLines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Updated checksums -> $SumsPath" -ForegroundColor Cyan

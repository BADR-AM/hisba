param(
    [string]$Version = "",
    [switch]$RunTests
)

$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$csproj = Join-Path $repoRoot "src\BuffetManager.App\BuffetManager.App.csproj"
$issPath = Join-Path $repoRoot "installer\Hisba.iss"
$publishDir = Join-Path $repoRoot "publish\win-x64-sc"
$outputDir = Join-Path $repoRoot "dist"

$localDotnetDir = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet"
$localDotnetExe = Join-Path $localDotnetDir "dotnet.exe"
$dotnetExe = "dotnet"
if (Test-Path (Join-Path $localDotnetDir "sdk")) {
    $env:DOTNET_ROOT = $localDotnetDir
    $env:PATH = "$localDotnetDir;$env:PATH"
    $dotnetExe = $localDotnetExe
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content $csproj -Encoding UTF8
    $Version = ($projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1)
    if ([string]::IsNullOrWhiteSpace($Version)) { $Version = "1.6.0" }
}
$Version = $Version.Trim().TrimStart('v')

if ($RunTests) {
    Write-Host "Running unit tests..." -ForegroundColor Cyan
    & $dotnetExe test (Join-Path $repoRoot "BuffetManager.sln") -c Release --verbosity normal
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null

Write-Host "Publishing self-contained win-x64 package (v$Version)..." -ForegroundColor Cyan
& $dotnetExe publish $csproj `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:Version=$Version `
    -p:PublishReadyToRun=true `
    -p:DebugType=None `
    -p:DebugSymbols=false `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
    (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) {
    throw "ISCC.exe (Inno Setup 6) not found. Install JRSoftware.InnoSetup first."
}

Write-Host "Compiling Setup installer with $iscc..." -ForegroundColor Cyan
& $iscc "/DMyAppVersion=$Version" "/DPublishDir=$publishDir" "/DOutputDirPath=$outputDir" $issPath
if ($LASTEXITCODE -ne 0) { throw "ISCC.exe failed with exit code $LASTEXITCODE" }

$setupExe = Join-Path $outputDir "Hisba-Setup-$Version-win-x64.exe"
if (-not (Test-Path $setupExe)) {
    throw "Expected installer not found at $setupExe"
}

$info = Get-Item $setupExe
$sizeMb = [Math]::Round($info.Length / 1MB, 2)
Write-Host "Installer built successfully: $($info.FullName) ($sizeMb MB)" -ForegroundColor Green

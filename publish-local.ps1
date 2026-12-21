#Requires -Version 5.1
<#
.SYNOPSIS
  Local CI/CD: Vite build + dotnet publish. SQLite App_Data is kept.
.PARAMETER Output
  Publish folder. Default: <repo>\publish
.PARAMETER Restart
  Stop LearnIT.Api.exe, publish, start the published exe on http://localhost:5088
#>
param(
    [string]$Output = "",
    [switch]$Restart
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$RepoRoot = $PSScriptRoot
if (-not $RepoRoot) {
    $RepoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
}

$Frontend = Join-Path $RepoRoot "frontend"
$Backend = Join-Path $RepoRoot "backend"
if (-not $Output) {
    $Output = Join-Path $RepoRoot "publish"
}

function Stop-LearnItApi {
    Get-Process -Name "LearnIT.Api" -ErrorAction SilentlyContinue |
        ForEach-Object { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue }
    Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match "dotnet" -and $_.CommandLine -match "LearnIT" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
    Start-Sleep -Milliseconds 400
}

function Backup-AppData([string]$publishDir) {
    $data = Join-Path $publishDir "App_Data"
    $stash = Join-Path ([System.IO.Path]::GetTempPath()) ("learnit-appdata-" + [guid]::NewGuid().ToString("N"))
    if (Test-Path $data) {
        New-Item -ItemType Directory -Path $stash | Out-Null
        Copy-Item -Path (Join-Path $data "*") -Destination $stash -Recurse -Force -ErrorAction SilentlyContinue
        if (Get-ChildItem $stash -Force -ErrorAction SilentlyContinue) {
            return $stash
        }
        Remove-Item $stash -Recurse -Force -ErrorAction SilentlyContinue
    }
    return $null
}

function Restore-AppData([string]$publishDir, [string]$stash) {
    $data = Join-Path $publishDir "App_Data"
    New-Item -ItemType Directory -Path $data -Force | Out-Null

    if ($stash -and (Test-Path $stash)) {
        Copy-Item -Path (Join-Path $stash "*") -Destination $data -Recurse -Force
        Remove-Item $stash -Recurse -Force -ErrorAction SilentlyContinue
        return
    }

    $db = Join-Path $data "learnit.db"
    if (Test-Path $db) {
        return
    }

    foreach ($candidate in @(
            (Join-Path $Backend "App_Data\learnit.db"),
            (Join-Path $Backend "bin\Debug\net10.0\App_Data\learnit.db")
        )) {
        if (Test-Path $candidate) {
            Copy-Item $candidate $db -Force
            foreach ($side in @("-shm", "-wal")) {
                $extra = $candidate + $side
                if (Test-Path $extra) {
                    Copy-Item $extra ($db + $side) -Force
                }
            }
            Write-Host "SQLite: скопирован существующий learnit.db в App_Data."
            return
        }
    }
}

if (-not (Test-Path (Join-Path $Frontend "package.json"))) {
    throw "Не найден frontend: $Frontend"
}
if (-not (Test-Path (Join-Path $Backend "LearnIT.Api.csproj"))) {
    throw "Не найден backend: $Backend"
}

Write-Host "LearnIT publish -> $Output"
Stop-LearnItApi

$stash = Backup-AppData $Output

Push-Location $Frontend
try {
    if (-not (Test-Path "node_modules")) {
        Write-Host "npm install..."
        npm install
        if ($LASTEXITCODE -ne 0) { throw "npm install failed ($LASTEXITCODE)" }
    }
    Write-Host "npm run build..."
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed ($LASTEXITCODE)" }
}
finally {
    Pop-Location
}

Write-Host "dotnet publish -c Release..."
dotnet publish (Join-Path $Backend "LearnIT.Api.csproj") -c Release -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Restore-AppData $Output $stash

$exe = Join-Path $Output "LearnIT.Api.exe"
if (-not (Test-Path $exe)) {
    throw "Нет $exe после publish."
}

if ($Restart) {
    Write-Host "Запуск $exe на http://localhost:5088 (Production)."
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.WorkingDirectory = $Output
    $psi.UseShellExecute = $false
    $psi.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"] = "Production"
    $psi.EnvironmentVariables["ASPNETCORE_URLS"] = "http://localhost:5088"
    [void][System.Diagnostics.Process]::Start($psi)
    Write-Host "Сайт: http://localhost:5088"
    Write-Host "В Production user-secrets не читаются. Задайте XAI_API_KEY и CURSOR_API_KEY в окружении процесса."
}
else {
    Write-Host "Готово: $Output"
    Write-Host "Запуск:  cd `"$Output`"; `$env:ASPNETCORE_ENVIRONMENT='Production'; `$env:ASPNETCORE_URLS='http://localhost:5088'; .\LearnIT.Api.exe"
    Write-Host "Или:     .\publish-local.ps1 -Restart"
    Write-Host "Сайт: http://localhost:5088  (App_Data\learnit.db не затирается)"
}

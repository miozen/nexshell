[CmdletBinding()]
param(
    [ValidateSet('build', 'publish', 'run', 'test', 'clean')]
    [string]$Action = 'publish',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',

    [string]$Runtime = 'win-x64',

    # Default self-contained: bundle .NET runtime.
    # Pass -SelfContained:$false to use framework-dependent.
    [bool]$SelfContained = $true,

    [string]$OutputDir = '',

    # Override for per-build versions. CI passes an incrementing build number.
    [string]$BuildVersion = ''
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path

$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$project = Join-Path $scriptDir 'NexShell.csproj'
$testProject = Join-Path $scriptDir 'tests\NexShell.Tests.csproj'
$framework = 'net10.0-windows'

$sourceVersion = ([xml](Get-Content -Raw $project)).Project.PropertyGroup.Version | Select-Object -First 1
if (-not $BuildVersion) { $BuildVersion = $sourceVersion }
$BuildVersion = $BuildVersion.TrimStart('v', 'V')
if ($BuildVersion -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') {
    Fail "Invalid build version: $BuildVersion"
}
$assemblyVersion = $BuildVersion
if (($assemblyVersion -split '\.').Count -eq 3) { $assemblyVersion += '.0' }
$versionArgs = @("-p:Version=$BuildVersion", "-p:AssemblyVersion=$assemblyVersion", "-p:FileVersion=$assemblyVersion")
Write-Host "[INFO] Build version: $BuildVersion (assembly $assemblyVersion)"

function Fail($message) {
    Write-Host "[ERROR] $message" -ForegroundColor Red
    exit 1
}

function Find-Dotnet {
    if ($env:NEXSHELL_DOTNET) {
        if (Test-Path -LiteralPath $env:NEXSHELL_DOTNET) {
            return $env:NEXSHELL_DOTNET
        }
        Fail "NEXSHELL_DOTNET is set but the file does not exist: $env:NEXSHELL_DOTNET"
    }

    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    Fail 'dotnet was not found in PATH. Install .NET SDK 10 or set NEXSHELL_DOTNET to dotnet.exe.'
}

function Invoke-Dotnet {
    param(
        [string[]]$Arguments
    )

    if (-not $Arguments -or $Arguments.Count -eq 0) {
        Fail 'Invoke-Dotnet called without arguments.'
    }

    Write-Host "> dotnet $($Arguments -join ' ')"
    & $dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

function Test-SourceAssets {
    $required = @(
        'web\terminal.html',
        'web\xterm.js',
        'web\xterm.css',
        'web\addon-fit.js'
    )

    foreach ($item in $required) {
        $path = Join-Path $scriptDir $item
        if (-not (Test-Path -LiteralPath $path)) {
            Fail "Required web asset is missing from source: $item"
        }
    }
}

function Test-PublishOutput($publishDir) {
    $required = @(
        'NexShell.exe',
        'web\terminal.html',
        'web\xterm.js',
        'web\xterm.css',
        'web\addon-fit.js'
    )

    foreach ($item in $required) {
        $path = Join-Path $publishDir $item
        if (-not (Test-Path -LiteralPath $path)) {
            Fail "Required publish file is missing: $item"
        }
    }

    $loader = Get-ChildItem -LiteralPath $publishDir -Filter 'WebView2Loader.dll' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $loader) {
        Fail 'WebView2Loader.dll was not copied to publish output.'
    }

    Write-Host '[OK] Publish output contains NexShell.exe, web assets, and WebView2Loader.dll.' -ForegroundColor Green
    if ($SelfContained) {
        Write-Host '[OK] Self-contained: .NET runtime is bundled with the publish output.' -ForegroundColor Green
    } else {
        Write-Host '[WARN] Framework-dependent publish: target needs .NET 10 Desktop Runtime.' -ForegroundColor Yellow
    }
    Write-Host '[INFO] WebView2 Evergreen Runtime is still NOT bundled (system component on Win10/11).'
    Write-Host '       If missing: winget install Microsoft.EdgeWebView2Runtime'
}

Push-Location -LiteralPath $scriptDir
try {
    if (-not (Test-Path -LiteralPath $project)) {
        Fail "Project file not found: $project"
    }

    Test-SourceAssets
    $dotnet = Find-Dotnet
    Write-Host "[INFO] dotnet: $dotnet"
    & $dotnet --version
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }

    $selfContainedValue = 'false'
    if ($SelfContained) {
        $selfContainedValue = 'true'
    }

    if ($Action -eq 'clean') {
        $paths = @(
            (Join-Path $scriptDir 'bin'),
            (Join-Path $scriptDir 'obj'),
            (Join-Path $scriptDir 'publish')
        )
        foreach ($path in $paths) {
            if (Test-Path -LiteralPath $path) {
                Write-Host "[INFO] Removing $path"
                Remove-Item -LiteralPath $path -Recurse -Force
            }
        }
        Write-Host '[OK] Clean complete.' -ForegroundColor Green
        exit 0
    }

    try {
        Get-Process -Name 'NexShell' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    } catch {
        Write-Host '[WARN] Could not stop an existing NexShell process; continuing.' -ForegroundColor Yellow
    }

    if ($Action -eq 'test') {
        if (-not (Test-Path -LiteralPath $testProject)) {
            Fail "Test project not found: $testProject"
        }
        Invoke-Dotnet @('restore', $testProject)
        Invoke-Dotnet @('test', $testProject, '-c', $Configuration, '--no-restore', '--verbosity', 'minimal', '-nologo')
        Write-Host '[OK] Tests passed.' -ForegroundColor Green
        exit 0
    }

    Invoke-Dotnet @('restore', $project, '-r', $Runtime)

    if ($Action -eq 'build' -or $Action -eq 'run') {
        Invoke-Dotnet (@('build', $project, '-c', $Configuration, '-r', $Runtime, '--self-contained', $selfContainedValue) + $versionArgs + @('--verbosity', 'minimal', '-nologo', '--no-restore'))
        $exe = Join-Path $scriptDir (Join-Path 'bin' (Join-Path $Configuration (Join-Path $framework (Join-Path $Runtime 'NexShell.exe'))))
        if (-not (Test-Path -LiteralPath $exe)) {
            Fail "Build succeeded but executable was not found: $exe"
        }
        Write-Host "[OK] Build output: $exe" -ForegroundColor Green

        if ($Action -eq 'run') {
            Write-Host '[INFO] Starting NexShell...'
            Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe)
        }
        exit 0
    }

    if (-not $OutputDir) {
        $OutputDir = Join-Path $scriptDir (Join-Path 'publish' $Runtime)
    }
    if (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
        $OutputDir = Join-Path $scriptDir $OutputDir
    }

    if (Test-Path -LiteralPath $OutputDir) {
        Write-Host "[INFO] Removing previous publish output: $OutputDir"
        Remove-Item -LiteralPath $OutputDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null

    Invoke-Dotnet (@('publish', $project, '-c', $Configuration, '-r', $Runtime, '--self-contained', $selfContainedValue, '-o', $OutputDir) + $versionArgs + @('--verbosity', 'minimal', '-nologo', '--no-restore'))
    Test-PublishOutput $OutputDir
    Write-Host "[OK] Publish output: $OutputDir" -ForegroundColor Green
}
finally {
    Pop-Location
}

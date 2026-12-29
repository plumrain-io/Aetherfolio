[CmdletBinding(DefaultParameterSetName='Build')]
param(
    [string]$DalamudHome = $env:AETHERFOLIO_DALAMUD_HOME,
    [Parameter(ParameterSetName='Build')][switch]$Deploy,
    [Parameter(Mandatory, ParameterSetName='Validate')][switch]$NoBuild
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$global:LASTEXITCODE = 0
$repositoryRoot = Split-Path -Parent $PSScriptRoot

Push-Location $repositoryRoot
try {
    $requiredSdk = (Get-Content -LiteralPath 'global.json' -Raw | ConvertFrom-Json).sdk.version
    $dotnetPath = $null
    $portableDotnetRoot = Join-Path $repositoryRoot '.local/dotnet-win-x64'
    if ($env:AETHERFOLIO_DOTNET_ROOT) {
        $dotnetPath = Join-Path $env:AETHERFOLIO_DOTNET_ROOT 'dotnet.exe'
    }
    elseif (Test-Path -LiteralPath (Join-Path $portableDotnetRoot 'dotnet.exe') -PathType Leaf) {
        $dotnetPath = Join-Path $portableDotnetRoot 'dotnet.exe'
    }
    else {
        $dotnetCommand = Get-Command 'dotnet.exe' -CommandType Application -ErrorAction SilentlyContinue
        if ($dotnetCommand) { $dotnetPath = $dotnetCommand.Source }
        elseif ($env:ProgramFiles) { $dotnetPath = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
    }
    if (-not $dotnetPath -or -not (Test-Path -LiteralPath $dotnetPath -PathType Leaf)) {
        throw "Install Windows x64 .NET SDK $requiredSdk, then rerun this script. A runtime alone is insufficient. Download: https://dotnet.microsoft.com/download/dotnet/10.0"
    }
    $installedSdks = @(& $dotnetPath --list-sdks)
    if ($LASTEXITCODE -ne 0) { throw 'Unable to query installed Windows .NET SDKs.' }
    $sdkPattern = '^' + [Regex]::Escape($requiredSdk) + '\s+\['
    if (@($installedSdks | Where-Object { $_ -match $sdkPattern }).Count -eq 0) {
        throw "Windows x64 .NET SDK $requiredSdk is required by global.json but is not installed. A runtime alone is insufficient. Download: https://dotnet.microsoft.com/download/dotnet/10.0"
    }
    $selectedSdk = (& $dotnetPath --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $selectedSdk -ne $requiredSdk) {
        throw "Expected SDK $requiredSdk; dotnet selected '$selectedSdk'. Check global.json and AETHERFOLIO_DOTNET_ROOT."
    }

    $profileConfig = Get-Content -LiteralPath 'scripts/release/cn.json' -Raw | ConvertFrom-Json
    $requiredApiLevel = [int]$profileConfig.api
    if (-not $DalamudHome) {
        if (-not $env:APPDATA) { throw 'APPDATA is unavailable; set AETHERFOLIO_DALAMUD_HOME to the installed SDK folder.' }
        $hooksRoot = Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks'
        if (-not (Test-Path -LiteralPath $hooksRoot -PathType Container)) {
            throw "Dalamud SDK folders were not found at '$hooksRoot'. Set AETHERFOLIO_DALAMUD_HOME."
        }
        $candidates = foreach ($directory in Get-ChildItem -LiteralPath $hooksRoot -Directory) {
            $assemblyPath = Join-Path $directory.FullName 'Dalamud.dll'
            if (-not (Test-Path -LiteralPath $assemblyPath -PathType Leaf)) { continue }
            try {
                $assembly = [Reflection.AssemblyName]::GetAssemblyName($assemblyPath)
                if ($assembly.Version.Major -eq $requiredApiLevel) { $directory }
            }
            catch { }
        }
        $selected = $candidates | Sort-Object `
            @{ Expression = { $_.Name -eq 'dev' }; Descending = $true },
            @{ Expression = { $_.Name }; Descending = $true } | Select-Object -First 1
        if (-not $selected) {
            throw "No installed Dalamud SDK matching API level $requiredApiLevel was found. Set AETHERFOLIO_DALAMUD_HOME."
        }
        $DalamudHome = $selected.FullName
    }
    if (-not (Test-Path -LiteralPath (Join-Path $DalamudHome 'Dalamud.dll') -PathType Leaf)) {
        throw "Dalamud.dll was not found at '$DalamudHome'. Set AETHERFOLIO_DALAMUD_HOME to an installed SDK folder."
    }
    $DalamudHome = (Resolve-Path -LiteralPath $DalamudHome).Path
    $hostDependencies = @(
        'Dalamud.dll',
        'Dalamud.Bindings.ImGui.dll',
        'Lumina.dll',
        'Lumina.Excel.dll',
        'FFXIVClientStructs.dll',
        'InteropGenerator.Runtime.dll',
        'HexaGen.Runtime.dll',
        'cimgui.dll'
    )
    foreach ($dependencyName in $hostDependencies) {
        $dependencyPath = Join-Path $DalamudHome $dependencyName
        if (-not (Test-Path -LiteralPath $dependencyPath -PathType Leaf)) { throw "Missing host dependency: $dependencyName" }
    }
    $actualApiLevel = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $DalamudHome 'Dalamud.dll')).Version.Major
    if ($actualApiLevel -ne $requiredApiLevel) {
        throw "The installed Dalamud API level ($actualApiLevel) does not match the CN build profile ($requiredApiLevel)."
    }

    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    # The release entry point already restored and built the complete solution.
    if (-not $NoBuild) {
        & $dotnetPath build 'Aetherfolio.slnx' -c Release "-p:DalamudHome=$DalamudHome"
        if ($LASTEXITCODE) { throw "Solution build failed with exit code $LASTEXITCODE." }
    }
    foreach ($validationProject in @('tests/Aetherfolio.Core.Tests', 'tests/Aetherfolio.Boundary.Tests', 'tests/Aetherfolio.DeveloperApi.Tests')) {
        & $dotnetPath run --no-build --project $validationProject -c Release
        if ($LASTEXITCODE -ne 0) { throw "Validation failed for $validationProject with exit code $LASTEXITCODE." }
    }
    $native = 'tests/Aetherfolio.Native.Tests'
    $nativeOutput = & $dotnetPath msbuild "$native/Aetherfolio.Native.Tests.csproj" -nologo -getProperty:TargetDir -p:Configuration=Release "-p:DalamudHome=$DalamudHome"
    if ($LASTEXITCODE -or !$nativeOutput) { throw 'Missing Native test output directory.' }
    # Compare this run's actual inputs, never a previous SDK release.
    foreach ($name in $hostDependencies) {
        if ((Get-FileHash -LiteralPath (Join-Path $nativeOutput $name)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $DalamudHome $name)).Hash) {
            throw "Native test output differs from the selected SDK: $name. Clean the test output and rebuild."
        }
    }
    & $dotnetPath run --no-build --project $native -c Release "-p:DalamudHome=$DalamudHome"
    if ($LASTEXITCODE -ne 0) { throw "Native reader validation failed with exit code $LASTEXITCODE." }

    $hadDalamudHomeEnvironment = Test-Path Env:DalamudHome
    $previousDalamudHomeEnvironment = $env:DalamudHome
    try {
        $env:DalamudHome = $DalamudHome
        & $dotnetPath format whitespace 'Aetherfolio.slnx' --verify-no-changes --no-restore
        if ($LASTEXITCODE -ne 0) { throw 'C# whitespace formatting verification failed.' }
    }
    finally {
        if ($hadDalamudHomeEnvironment) { $env:DalamudHome = $previousDalamudHomeEnvironment }
        else { Remove-Item Env:DalamudHome -ErrorAction SilentlyContinue }
    }

    if (-not $Deploy) {
        Write-Host 'Build and validation completed. .local/dev-plugin was not updated; no game reload was triggered.'
        return
    }

    $outputDirectory = Join-Path $repositoryRoot 'src/Aetherfolio/bin/Release/net10.0-windows7.0'
    $developmentPluginDirectory = Join-Path $repositoryRoot '.local/dev-plugin'
    $null = New-Item -ItemType Directory -Path $developmentPluginDirectory -Force
    foreach ($dependencyName in $hostDependencies) {
        if (Test-Path -LiteralPath (Join-Path $outputDirectory $dependencyName)) {
            throw "Host library must not be bundled: $dependencyName"
        }
    }
    # Private dependencies and resources first; the host watches only the main DLL.
    foreach ($file in Get-ChildItem -LiteralPath $outputDirectory -Recurse -File) {
        $relative = $file.FullName.Substring($outputDirectory.Length + 1)
        if ($relative -eq 'Aetherfolio.dll') { continue }
        $destination = Join-Path $developmentPluginDirectory $relative
        $null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
    }
    Copy-Item -LiteralPath (Join-Path $outputDirectory 'Aetherfolio.dll') -Destination (Join-Path $developmentPluginDirectory 'Aetherfolio.dll') -Force
    Write-Host 'Build and validation completed: .local/dev-plugin/Aetherfolio.dll. Launcher configuration was not modified.'
}
finally {
    Pop-Location
}

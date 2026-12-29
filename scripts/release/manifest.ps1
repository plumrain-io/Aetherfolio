#requires -Version 7.4
param([Parameter(Mandatory)][string]$AssemblyPath, [Parameter(Mandatory)][string]$ProductVersion,
      [Parameter(Mandatory)][string]$HostDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$project = [xml](Get-Content "$PSScriptRoot/../../src/Aetherfolio/Aetherfolio.csproj" -Raw)
$versions = $project.SelectNodes('/Project/PropertyGroup/Version')
if ($versions.Count -ne 1 -or $versions[0].InnerText -cne $ProductVersion) {
    throw 'Expected a single explicit project Version; SDK defaults and overrides are not allowed.'
}
$assembly = [Reflection.AssemblyName]::GetAssemblyName($AssemblyPath)
$api = (Get-Content "$PSScriptRoot/cn.json" -Raw | ConvertFrom-Json).api
$hostName = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $HostDirectory 'Dalamud.dll'))
if ($hostName.Name -cne 'Dalamud' -or $hostName.Version.Major -ne $api) { throw 'Unexpected Dalamud SDK.' }
if ($ProductVersion -cnotmatch '^(0|[1-9][0-9]*)(\.(0|[1-9][0-9]*)){2}$' -or
    $assembly.Name -cne 'Aetherfolio' -or $assembly.Version.ToString() -cne "$ProductVersion.0") {
    throw 'Expected Aetherfolio with a three-part project Version matching the assembly.'
}
$manifest = Get-Content "$PSScriptRoot/../../src/Aetherfolio/Aetherfolio.json" -Raw | ConvertFrom-Json -AsHashtable
$manifest.Add('InternalName', $assembly.Name)
$manifest.Add('AssemblyVersion', $assembly.Version.ToString())
$manifest.Add('DalamudApiLevel', $api)
$manifest | ConvertTo-Json | Set-Content -LiteralPath ([IO.Path]::ChangeExtension($AssemblyPath, '.json')) -Encoding utf8NoBOM

#requires -Version 7.4
param([string]$Directory)
$ErrorActionPreference = 'Stop'
$versions = [ordered]@{}
foreach ($file in $args) {
    $assembly = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $Directory $file))
    if ("$($assembly.Name).dll" -cne $file) { throw "Wrong SDK assembly identity: $file" }
    $versions[$file] = $assembly.Version.ToString()
}
$versions | ConvertTo-Json -Compress

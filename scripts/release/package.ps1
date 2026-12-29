#requires -Version 7.4
param([Parameter(Mandatory)][ValidateSet('pack','check')][string]$Mode,
      [Parameter(Mandatory)][string]$Directory, [string]$BinaryDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$paths = [ordered]@{
    'Aetherfolio.dll' = ''
    'Aetherfolio.Core.dll' = ''
    'Aetherfolio.deps.json' = ''
    'Aetherfolio.json' = ''
    'images/icon.png' = 'src/Aetherfolio/Resources/icon.png'
    'LICENSE' = 'LICENSE'
    'THIRD-PARTY-NOTICES.md' = 'THIRD-PARTY-NOTICES.md'
    'licenses/gathering-node-data.NOTICE' = 'external/gathering-node-data.NOTICE'
}
$resources = @{
    'Aetherfolio.GatheringNodePositions' = 'external/gathering-node-data/GatherBuddy/CustomInfo/world_locations.json'
    'Aetherfolio.ItemPatches' = 'external/teamcraft-data/libs/data/src/lib/json/item-patch.json'
    'Aetherfolio.PatchNames' = 'external/teamcraft-data/libs/data/src/lib/json/patch-names.json'
    'Aetherfolio.VendorNpcLocations' = 'src/Aetherfolio.Core/Resources/vendor-npc-locations.json'
    'Aetherfolio.PinyinData' = 'external/pinyin-data/pinyin.txt'
    'Aetherfolio.PinyinData.LICENSE' = 'external/pinyin-data/LICENSE'
    'Aetherfolio.TeamcraftData.LICENSE' = 'external/teamcraft-data/LICENSE'
    'Aetherfolio.Achievements.achievement-availability.json' = 'src/Aetherfolio/Resources/achievement-availability.json'
}
foreach ($data in 'pinyin-data','teamcraft-data','gathering-node-data') {
    $paths["licenses/$data.LICENSE"] = "external/$data/LICENSE"
}
foreach ($item in 'zh-CN.json','en-US.json','icon.png','tray-icon.png','plumrain-lockup-reverse.png') {
    $resources["Aetherfolio.Resources.$item"] = "src/Aetherfolio/Resources/$item"
}

function Digest([byte[]]$bytes) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}
function Compare-Source($name, $hash, $relative) {
    if ($Mode -eq 'pack' -and $relative -and (Get-FileHash -LiteralPath "$root/$relative").Hash -ne $hash) {
        throw "Not the audited source: $name"
    }
}

# Read metadata and managed resources without loading or executing the supplied assemblies.
$embedded = [ordered]@{}
function Read-Assembly([byte[]]$bytes, $file) {
    $reader = [System.Reflection.PortableExecutable.PEReader]::new([IO.MemoryStream]::new($bytes, $false))
    try {
        $meta = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($reader)
        $assembly = $meta.GetAssemblyDefinition()
        $id = $meta.GetString($assembly.Name)
        if ("$id.dll" -cne $file) { throw "Assembly identity mismatch: $file" }
        $refs = [ordered]@{}
        foreach ($handle in $meta.AssemblyReferences) {
            $ref = $meta.GetAssemblyReference($handle)
            $refs.Add($meta.GetString($ref.Name), $ref.Version.ToString())
        }
        $data = $reader.GetSectionData($reader.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
        foreach ($handle in $meta.ManifestResources) {
            $res = $meta.GetManifestResource($handle)
            $key = $meta.GetString($res.Name)
            if (!$res.Implementation.IsNil -or $key -cnotin $resources.Keys) { throw "Unexpected resource: $key" }
            $offset = [int]$res.Offset
            $size = [BitConverter]::ToInt32([byte[]]$data.GetContent($offset,4),0)
            $hash = Digest ([byte[]]$data.GetContent(($offset+4),$size))
            Compare-Source $key $hash $resources[$key]
            $embedded.Add($key, $hash)
        }
        return [ordered]@{ name=$id; version=$assembly.Version.ToString(); references=$refs }
    } finally { $reader.Dispose() }
}

$zip = Join-Path $Directory 'latest.zip'
if ($Mode -eq 'pack') {
    if (!$BinaryDirectory) { throw 'Missing binary directory.' }
    $writer = [IO.Compression.ZipFile]::Open($zip, 'Create')
    try {
        foreach ($name in $paths.Keys) {
            $file = Get-Item -LiteralPath (Join-Path $BinaryDirectory $name)
            if ($file.LinkType) { throw "Linked output: $name" }
            $entry = $writer.CreateEntry($name)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $output = $entry.Open()
            try { $output.Write([IO.File]::ReadAllBytes($file.FullName)) } finally { $output.Dispose() }
        }
    } finally { $writer.Dispose() }
}

if ((Get-Item -LiteralPath $zip).Length -gt 32MB) { throw 'Oversized ZIP' }
try { $archive = [IO.Compression.ZipFile]::OpenRead($zip) }
catch { throw 'ZIP directory missing or corrupt' }
$files = [ordered]@{}
$assemblies = [ordered]@{}
try {
    if ($archive.Entries.Count -ne $paths.Count) { throw 'Unexpected ZIP member count' }
    foreach ($entry in $archive.Entries) {
        $name = $entry.FullName
        if ($name -cnotin $paths.Keys -or $files.Contains($name) -or
            ($entry.ExternalAttributes -band 0xf0000000L) -eq 0xa0000000L -or
            $entry.Length -lt 1 -or $entry.Length -gt 16MB) { throw "Illegal ZIP member: $name" }
        $stream = $entry.Open()
        try {
            $bytes = [byte[]]::new($entry.Length)
            $stream.ReadExactly($bytes,0,$bytes.Length)
            if ($stream.ReadByte() -ne -1) { throw 'Length mismatch' }
        } finally { $stream.Dispose() }
        $hash = Digest $bytes
        Compare-Source $name $hash $paths[$name]
        $files.Add($name, [ordered]@{bytes=$bytes.Length; sha256=$hash})
        foreach ($encoding in [Text.Encoding]::ASCII,[Text.Encoding]::Unicode) {
            if ($encoding.GetString($bytes) -match '(?i)[a-z]:[\\/]+(?:users|actions-runner|a[\\/]|work[\\/])|-----BEGIN [\w ]*PRIVATE KEY-----|github_pat_[\w]{20,}|gh[pousr]_[a-zA-Z0-9]{30,}') {
                throw "Potential private data in $name"
            }
        }
        if ($name.EndsWith('.dll')) { $assemblies[$name] = Read-Assembly $bytes $name }
        if ($name -ceq 'Aetherfolio.json') { $manifest = [Text.UTF8Encoding]::new($false,$true).GetString($bytes) }
        if ($name -ceq 'Aetherfolio.deps.json') { $deps = [Text.UTF8Encoding]::new($false,$true).GetString($bytes) }
    }
} finally { $archive.Dispose() }
if ($embedded.Count -ne $resources.Count -or $embedded['Aetherfolio.Resources.icon.png'] -cne $files['images/icon.png'].sha256) {
    throw 'Resource set or icon mismatch'
}
$seven = (Get-Command 7z.exe -CommandType Application).Source
& $seven t -tzip -bd -y -- $zip | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'ZIP integrity or CRC failed' }
[ordered]@{
    sha256=(Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
    files=$files; assemblies=$assemblies; resources=$embedded; manifest=$manifest; deps=$deps
} | ConvertTo-Json -Depth 8 -Compress

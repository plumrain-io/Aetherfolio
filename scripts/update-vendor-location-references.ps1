[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$sourceRoot = Join-Path $repositoryRoot 'external/teamcraft-data'
$expectedCommit = 'f2918cca2b159d05f569e24b5828b5af38444d0a'
$actualCommit = (& git -C $sourceRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0 -or $actualCommit -ne $expectedCommit) {
    throw 'Initialize the pinned external/teamcraft-data dependency before generating references.'
}

# 只在开发期读取上游大文件；产品仅嵌入商店NPC的坐标，不携带名称、交易或完整NPC目录。
$npcJson = & git -C $sourceRoot show 'HEAD:libs/data/src/lib/json/npcs.json'
if ($LASTEXITCODE -ne 0) { throw 'Unable to read pinned NPC data.' }
$shopJson = & git -C $sourceRoot show 'HEAD:libs/data/src/lib/json/shops-by-npc.json'
if ($LASTEXITCODE -ne 0) { throw 'Unable to read pinned shop NPC identities.' }
$npcs = ($npcJson -join "`n") | ConvertFrom-Json -AsHashtable
$shops = ($shopJson -join "`n") | ConvertFrom-Json -AsHashtable
# 当前客户端已核实有商店端点、但固定版shops-by-npc未列出的NPC；仅补其公开坐标。
$additionalNpcIds = @(
    '1001616', '1002389', '1003076', '1003632',
    '1019107', '1019684', '1027542', '1036722'
)
$npcKeys = @($shops.Keys) + $additionalNpcIds
$references = @(
    foreach ($npcKey in ($npcKeys | Sort-Object { [uint32]$_ } -Unique)) {
        $npc = $npcs[$npcKey]
        if ($null -eq $npc -or -not $npc.ContainsKey('position')) { continue }
        $position = $npc.position
        if ($null -eq $position -or -not $position.ContainsKey('map') -or
            -not $position.ContainsKey('x') -or -not $position.ContainsKey('y')) { continue }
        $map = [uint32]$position.map
        $x = [double]$position.x
        $y = [double]$position.y
        if ($map -eq 0 -or -not [double]::IsFinite($x) -or -not [double]::IsFinite($y) -or
            $x -le 0 -or $x -gt 100 -or $y -le 0 -or $y -gt 100) { continue }
        [ordered]@{ npc = [uint32]$npcKey; map = $map; x = $x; y = $y }
    }
)
if ($references.Count -eq 0 -or $references.Count -gt 2000) {
    throw 'Unexpected reference count; review the upstream schema before regenerating.'
}
$document = [ordered]@{ schema = 1; source = $expectedCommit; locations = $references }
$destination = Join-Path $repositoryRoot 'src/Aetherfolio.Core/Resources/vendor-npc-locations.json'
$null = New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force
$document | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $destination -Encoding utf8NoBOM
Write-Host "Generated $($references.Count) vendor NPC location references from the pinned Teamcraft data."

#requires -Version 7.4
param(
    [Parameter(Mandatory)][string]$Destination,
    [ValidateSet('all','resolve','prepare')][string]$Mode = 'all',
    [string]$Provider, [string]$Revision, [string]$ExpectedSha256, [string]$Archive,
    [string]$Cache = "$PSScriptRoot/../../.cache/af-sdk", [switch]$FetchData
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Provider -eq 'default') { $Provider = '' }
if ($Mode -eq 'prepare' -and ($Provider -or $Revision)) { throw 'Choose source at resolve time only.' }
if ($Mode -eq 'resolve' -and ($FetchData -or $Archive -or $ExpectedSha256)) { throw 'Use these options during preparation.' }
& node "$PSScriptRoot/sdk.mjs" $Mode $Destination "$Provider" "$Revision" $Cache "$Archive" "$ExpectedSha256"
if ($LASTEXITCODE) { throw 'Dalamud dependency preparation failed.' }

# On a fresh parent checkout only. Fetch the gitlink commit, not the remote default branch.
if ($FetchData) {
    Push-Location "$PSScriptRoot/../.."
    try {
        $env:GIT_TERMINAL_PROMPT = '0'
        $PSNativeCommandUseErrorActionPreference = $true
        $inputs = @{
            'pinyin-data' = @('pinyin.txt')
            'teamcraft-data' = @('libs/data/src/lib/json/item-patch.json','libs/data/src/lib/json/patch-names.json')
            'gathering-node-data' = @('GatherBuddy/CustomInfo/world_locations.json')
        }
        foreach ($data in $inputs.Keys) {
            $dir = "external/$data"
            $line = git ls-tree HEAD -- $dir
            if (!$line -or $line -cnotmatch '^160000 commit ([0-9a-f]{40})\t') { throw "Missing gitlink: $dir" }
            $pin = $Matches[1]
            $url = git config --file .gitmodules --get "submodule.$dir.url"
            if ($url -cnotmatch '^https://github\.com/[\w.-]+/[\w.-]+\.git$') { throw 'Expected public GitHub URL' }
            if ((Test-Path $dir) -and (Get-ChildItem -Force $dir)) { throw "Not an empty checkout: $dir" }
            git init -q $dir
            # Match the reviewed Windows inputs, independent of runner-wide Git settings.
            $autoCrlf = if ($data -eq 'pinyin-data') { 'false' } else { 'true' }
            git -C $dir config core.autocrlf $autoCrlf
            git -C $dir remote add origin $url
            git -C $dir config remote.origin.promisor true
            git -C $dir config remote.origin.partialclonefilter blob:none
            git -C $dir fetch --filter=blob:none --no-tags --depth=1 origin $pin
            $paths = @('LICENSE') + $inputs[$data]
            $patterns = @($paths | ForEach-Object { "/$_" })
            git -C $dir sparse-checkout set --no-cone -- @patterns
            git -C $dir checkout --detach $pin
            if ((git -C $dir rev-parse HEAD) -cne $pin) { throw 'Data pin drift' }
            foreach ($p in $paths) { if (!(Test-Path -LiteralPath "$dir/$p" -PathType Leaf)) { throw "Missing $p" } }
        }
    } finally { Pop-Location }
}

#requires -Version 7.4
param([Parameter(Mandatory)][uri]$Url, [Parameter(Mandatory)][int]$Limit)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# No credentials, cookies, arbitrary redirects or logging of signed asset URLs.
if ($Url.Scheme -ne 'https' -or !$Url.IsDefaultPort -or $Url.UserInfo -or
    $Url.Host -notin 'github.com','api.github.com','raw.githubusercontent.com') { throw 'Unexpected SDK URL.' }
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$handler.UseCookies = $false
$client = [Net.Http.HttpClient]::new($handler)
$client.DefaultRequestHeaders.UserAgent.ParseAdd('Aetherfolio-build/1')
$client.DefaultRequestHeaders.Accept.ParseAdd('application/octet-stream')
try {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        $timer = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(2))
        $response = $null
        try {
            $mode = [Net.Http.HttpCompletionOption]::ResponseHeadersRead
            $response = $client.GetAsync($Url, $mode, $timer.Token).GetAwaiter().GetResult()
            if ([int]$response.StatusCode -in 301,302,303,307,308) {
                $target = $response.Headers.Location
                if (!$target -or $target.Scheme -ne 'https' -or !$target.IsDefaultPort -or $target.UserInfo -or
                    $target.Host -notin 'release-assets.githubusercontent.com','objects.githubusercontent.com') {
                    throw 'Untrusted SDK redirect.'
                }
                $response.Dispose()
                $response = $client.GetAsync($target, $mode, $timer.Token).GetAwaiter().GetResult()
            }
            $status = [int]$response.StatusCode
            if ($status -in 408,429,500,502,503,504) { throw [Net.Http.HttpRequestException]::new("HTTP $status") }
            if ($status -ne 200) { throw "SDK download returned HTTP $status." }
            if ($response.Content.Headers.ContentLength -gt $Limit) { throw 'Oversized SDK download.' }
            $response.Content.LoadIntoBufferAsync($Limit, $timer.Token).GetAwaiter().GetResult() | Out-Null
            $bytes = $response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
            [Console]::OpenStandardOutput().Write($bytes, 0, $bytes.Length)
            return
        } catch [Net.Http.HttpRequestException], [OperationCanceledException], [IO.IOException] {
            if ($attempt -eq 3) { throw "SDK download failed after $attempt attempts: $($_.Exception.GetType().Name)" }
            Start-Sleep -Seconds $attempt
        } finally {
            if ($response) { $response.Dispose() }
            $timer.Dispose()
        }
    }
} finally { $client.Dispose() }

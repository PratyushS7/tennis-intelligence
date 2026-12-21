#requires -Version 7.4
param(
    [Parameter(Mandatory)][uri]$BaseUrl,
    [ValidatePattern('^[0-9a-f]{40}$')][string]$Commit,
    [string]$StagingService,
    [ValidateRange(1, 900)][int]$TimeoutSeconds = 120
)

$ErrorActionPreference = 'Stop'
if (!$BaseUrl.IsAbsoluteUri -or ($BaseUrl.Scheme -ne 'https' -and !$BaseUrl.IsLoopback)) {
    throw 'Use HTTPS except on loopback.'
}
$deadline = [DateTimeOffset]::UtcNow.AddSeconds($TimeoutSeconds)
do {
    $health = $null
    try {
        $health = Invoke-RestMethod -Uri ([uri]::new($BaseUrl, '/api/health')) -ResponseHeadersVariable headers `
            -MaximumRedirection 0 -TimeoutSec 15
    }
    catch [System.Net.Http.HttpRequestException], [System.Threading.Tasks.TaskCanceledException] {
        # Render may be starting a sleeping instance or replacing the old one.
    }
    if ($health.status -eq 'ok') {
        if ($StagingService -and ($headers['X-Tennis-Staging-Service'] -join '') -cne $StagingService) {
            throw 'The running site does not identify itself as the expected staging service.'
        }
        if (!$Commit -or $health.commit -ceq $Commit) {
            $page = Invoke-WebRequest -Uri ([uri]::new($BaseUrl, '/History')) -TimeoutSec 15 -MaximumRedirection 2
            $destination = $page.BaseResponse.RequestMessage.RequestUri
            if ($destination.Authority -ne $BaseUrl.Authority -or $destination.AbsolutePath -ne '/Login' -or
                $page.Content -notmatch 'name="__RequestVerificationToken"' -or
                $page.Content -notmatch 'name="Password"') {
                throw 'Anonymous journal access did not lead to the sign-in form.'
            }
            Write-Host "Healthy revision $($health.commit); journal requires sign-in."
            return $health.commit
        }
    }
    Start-Sleep -Seconds 5
} while ([DateTimeOffset]::UtcNow -lt $deadline)

throw 'The expected healthy revision did not appear before the deadline.'

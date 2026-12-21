#requires -Version 7.4
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_REF -cne 'refs/heads/staging' -or $env:GITHUB_SHA -cnotmatch '^[0-9a-f]{40}$') {
    throw 'Staging requires a verified commit on the staging branch.'
}
if ($env:STAGING_URL -cnotmatch '^https://tennis-intelligence-staging(-[a-z0-9]+)?\.onrender\.com/?$') {
    throw 'Set STAGING_URL to the dedicated staging service URL.'
}
if ($env:STAGING_DEPLOY_HOOK -cnotmatch '^https://api\.render\.com/deploy/(srv-[a-z0-9]+)\?key=[^&#\s]+$') {
    throw 'Configure the staging environment deploy hook.'
}
$target = $Matches[1]
$check = Join-Path $PSScriptRoot 'Test-Deployment.ps1'
$current = & $check -BaseUrl $env:STAGING_URL -StagingService $target
if ($current -ceq $env:GITHUB_SHA) {
    Write-Host 'This revision is already live on staging.'
    return
}

# A ref pins the deployment to the tested commit, not a potentially newer branch head.
try {
    $null = Invoke-RestMethod -Method Post -Uri "$($env:STAGING_DEPLOY_HOOK)&ref=$env:GITHUB_SHA" `
        -MaximumRedirection 0 -TimeoutSec 30 -StatusCodeVariable status -SkipHttpErrorCheck
}
catch {
    # Never log a request exception containing the secret hook URL.
    throw 'Render could not be reached to start staging.'
}
if ($status -notin 200, 202) { throw "Render rejected the staging deploy (HTTP $status)." }
& $check -BaseUrl $env:STAGING_URL -StagingService $target -Commit $env:GITHUB_SHA -TimeoutSeconds 900

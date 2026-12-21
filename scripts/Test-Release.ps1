#requires -Version 7.4
# Build and exercise the two Dockerfile targets without any hosted credentials.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path -Parent $PSScriptRoot
$commit = git -C $root rev-parse HEAD
if ($env:GITHUB_SHA -and $env:GITHUB_SHA -cne $commit) {
    throw 'The checked-out commit does not match the workflow run.'
}

$tag = "tennis-ci-$([guid]::NewGuid().ToString('N'))"
$password = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$connection = "Host=127.0.0.1;Username=postgres;Password=$password;Pooling=false"
$containerIds = @()
$images = @()
$report = New-TemporaryFile
$check = Join-Path $PSScriptRoot 'Test-Deployment.ps1'
try {
    docker build --target tests --tag "${tag}:tests" $root
    $images += "${tag}:tests"
    docker build --target final --tag "${tag}:web" $root
    $images += "${tag}:web"

    # All three containers share loopback. Publish only the web port, on a random local port.
    $db = docker create --publish 127.0.0.1::8080 --env POSTGRES_DB=tennis_ci `
        --env "POSTGRES_PASSWORD=$password" postgres:18-alpine
    $containerIds += $db
    docker start $db | Out-Null
    $deadline = [DateTimeOffset]::UtcNow.AddMinutes(1)
    do {
        if ([DateTimeOffset]::UtcNow -ge $deadline) { throw 'PostgreSQL did not become ready.' }
        Start-Sleep -Seconds 1
        $ready = docker exec $db sh -c 'pg_isready -h 127.0.0.1 -U postgres -d tennis_ci -q && echo ready || echo waiting'
    } until ($ready -eq 'ready')

    $tests = docker create --network "container:$db" --env "TENNIS_TEST_POSTGRES=$connection;Database=postgres" `
        "${tag}:tests" --results-directory /results --logger 'trx;LogFileName=release.trx'
    $containerIds = @($tests) + $containerIds
    docker start --attach $tests
    docker cp "${tests}:/results/release.trx" $report.FullName
    $counts = ([xml](Get-Content -LiteralPath $report.FullName -Raw)).TestRun.ResultSummary.Counters
    if ([int]$counts.total -lt 1 -or $counts.total -ne $counts.passed) {
        throw 'Expected a non-empty test run with no failures or skips, including the PostgreSQL cases.'
    }

    $ownerPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $web = docker create --network "container:$db" --env "RENDER_GIT_COMMIT=$commit" `
        --env "ConnectionStrings__DefaultConnection=$connection;Database=tennis_ci" `
        --env "AppAuth__Password=$ownerPassword" "${tag}:web"
    $containerIds = @($web) + $containerIds
    docker start $web | Out-Null
    $address = docker port $db 8080/tcp
    & $check -BaseUrl "http://$address" -Commit $commit -TimeoutSeconds 90
    docker stop --timeout 10 $web | Out-Null

    # A plain schema restore isn't enough: recover an actual goal tied to the migrated owner.
    $seed = @'
INSERT INTO "DevelopmentGoals" ("Name", "Category", "Status", "CreatedAt", "PlayerId")
SELECT 'Recovery rehearsal', 'Technique', 'Active', '2026-01-01T00:00:00Z', "Id" FROM "Players" WHERE "Username" = 'owner';
'@
    docker exec $db psql -X -U postgres -d tennis_ci -v ON_ERROR_STOP=1 -c $seed
    docker exec $db pg_dump -U postgres --format=custom --no-owner --no-privileges -f /tmp/ci.dump tennis_ci
    docker exec $db createdb -U postgres tennis_staging
    docker exec $db pg_restore -U postgres --exit-on-error --no-owner --no-privileges -d tennis_staging /tmp/ci.dump
    $staging = docker create --network "container:$db" --env ASPNETCORE_ENVIRONMENT=Staging `
        --env RENDER_SERVICE_ID=srv-rehearsal --env RENDER_GIT_BRANCH=staging --env "RENDER_GIT_COMMIT=$commit" `
        --env "ConnectionStrings__DefaultConnection=$connection;Database=tennis_staging" `
        --env "AppAuth__Password=$([guid]::NewGuid().ToString('N'))" "${tag}:web"
    $containerIds = @($staging) + $containerIds
    docker start $staging | Out-Null
    & $check -BaseUrl "http://$address" -StagingService 'srv-rehearsal' -Commit $commit -TimeoutSeconds 90
    $readback = @'
SELECT count(*) FROM "DevelopmentGoals" g JOIN "Players" p ON p."Id" = g."PlayerId"
WHERE p."Username" = 'owner' AND g."Name" = 'Recovery rehearsal';
'@
    $count = docker exec $db psql -X -U postgres -d tennis_staging -v ON_ERROR_STOP=1 -Atc $readback
    if ($count -ne '1') { throw 'Recovery rehearsal failed: the original goal and its player did not survive.' }
    Write-Host "Verified $($counts.passed) tests, the release image and a clean PostgreSQL restore."
}
finally {
    Remove-Item -LiteralPath $report.FullName
    foreach ($id in $containerIds) { docker rm --force --volumes $id | Out-Null }
    if ($images.Count) { docker image rm @images | Out-Null }
}

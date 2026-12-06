# Posts with an Idempotency-Key, restarts the API container, and posts again with the same key.
# The key lives in SQL Server, not in memory, so the answer survives the restart.
. "$PSScriptRoot\_common.ps1"

$key = 'restart-' + [guid]::NewGuid().ToString('N')
$body = '{"title":"Monitor flickers"}'

$before = Invoke-Api POST '/tickets' $body -Headers @{ 'Idempotency-Key' = $key }

Push-Location $script:RepoRoot
try { docker compose restart api | Out-Null } finally { Pop-Location }
Wait-ForHealth

$after = Invoke-Api POST '/tickets' $body -Headers @{ 'Idempotency-Key' = $key }
$idBefore = ($before.Body | ConvertFrom-Json).id
$idAfter = ($after.Body | ConvertFrom-Json).id
$rows = [int](Invoke-Sql "SELECT COUNT(*) FROM dbo.tickets WHERE id = $idBefore;")

$lines = @(
    "idempotency-restart.ps1 against $script:BaseUrl at $((Get-Date).ToUniversalTime().ToString('u'))",
    '',
    "key $key",
    "before restart -> $($before.Status), ticket id $idBefore",
    'api container restarted',
    "after restart  -> $($after.Status), ticket id $idAfter",
    "identical response body: $($before.Body -eq $after.Body)",
    "ticket rows with that id: $rows"
)
Write-Evidence 'idempotency-restart.txt' $lines

if ($idBefore -ne $idAfter -or $before.Body -ne $after.Body -or $rows -ne 1) { exit 1 }

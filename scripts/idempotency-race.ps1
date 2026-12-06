# Fires two POSTs with the same Idempotency-Key at the same moment.
# Expected: one ticket row, and both responses carry the same ticket id.
# Then reuses the key with a different body, which must be rejected.
. "$PSScriptRoot\_common.ps1"

$key = 'race-' + [guid]::NewGuid().ToString('N')
$body = '{"title":"VPN drops every hour"}'

$first = $script:Client.SendAsync((New-Request -Method POST -Path '/tickets' -Body $body -Headers @{ 'Idempotency-Key' = $key }))
$second = $script:Client.SendAsync((New-Request -Method POST -Path '/tickets' -Body $body -Headers @{ 'Idempotency-Key' = $key }))
[System.Threading.Tasks.Task]::WaitAll(@($first, $second))

$a = ConvertTo-Result $first.Result
$b = ConvertTo-Result $second.Result
$idA = ($a.Body | ConvertFrom-Json).id
$idB = ($b.Body | ConvertFrom-Json).id
$replayHeaderA = $first.Result.Headers.Contains('Idempotent-Replayed')
$replayHeaderB = $second.Result.Headers.Contains('Idempotent-Replayed')

$rows = [int](Invoke-Sql "SELECT COUNT(*) FROM dbo.tickets WHERE title = N'VPN drops every hour' AND id IN ($idA, $idB);")
$keys = [int](Invoke-Sql "SELECT COUNT(*) FROM dbo.idempotency_keys WHERE idempotency_key = N'$key';")

$reuse = Invoke-Api POST '/tickets' '{"title":"A different ticket"}' -Headers @{ 'Idempotency-Key' = $key }

$lines = @(
    "idempotency-race.ps1 against $script:BaseUrl at $((Get-Date).ToUniversalTime().ToString('u'))",
    '',
    "key $key",
    "request 1 -> $($a.Status), ticket id $idA, replayed=$replayHeaderA",
    "request 2 -> $($b.Status), ticket id $idB, replayed=$replayHeaderB",
    "same ticket id in both responses: $($idA -eq $idB)",
    "ticket rows created: $rows",
    "idempotency key rows: $keys",
    "same key, different body -> $($reuse.Status) $($reuse.ContentType)"
)
Write-Evidence 'idempotency-race.txt' $lines

if ($idA -ne $idB -or $rows -ne 1 -or $keys -ne 1 -or $reuse.Status -ne 422) { exit 1 }

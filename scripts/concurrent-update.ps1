# Two clients read the same ticket, then both PUT with the ETag they read.
# The first wins with 200; the second gets 412 instead of silently overwriting the first change.
. "$PSScriptRoot\_common.ps1"

$created = Invoke-Api POST '/tickets' '{"title":"Laptop will not boot"}'
$id = ($created.Body | ConvertFrom-Json).id

$clientA = Invoke-Api GET "/tickets/$id"
$clientB = Invoke-Api GET "/tickets/$id"

$putA = Invoke-Api PUT "/tickets/$id" '{"title":"Laptop will not boot","status":"in_progress"}' -Headers @{ 'If-Match' = $clientA.ETag }
$putB = Invoke-Api PUT "/tickets/$id" '{"title":"Laptop will not boot","status":"closed"}' -Headers @{ 'If-Match' = $clientB.ETag }
$noHeader = Invoke-Api PUT "/tickets/$id" '{"title":"Laptop will not boot","status":"closed"}'
$final = (Invoke-Api GET "/tickets/$id").Body | ConvertFrom-Json

$lines = @(
    "concurrent-update.ps1 against $script:BaseUrl at $((Get-Date).ToUniversalTime().ToString('u'))",
    '',
    "ticket $id",
    "client A read ETag $($clientA.ETag)",
    "client B read ETag $($clientB.ETag)",
    "client A PUT status=in_progress -> $($putA.Status) (new ETag $($putA.ETag))",
    "client B PUT status=closed      -> $($putB.Status) $($putB.ContentType)",
    "PUT without If-Match            -> $($noHeader.Status) $($noHeader.ContentType)",
    "final status in the database    -> $($final.status)"
)
Write-Evidence 'concurrent-update.txt' $lines

if ($putA.Status -ne 200 -or $putB.Status -ne 412 -or $noHeader.Status -ne 428 -or $final.status -ne 'in_progress') { exit 1 }

# Walks every page of GET /tickets with the keyset cursor while new tickets are being inserted.
# Checks: no ticket appears twice, and no ticket that existed before the walk is missed.
# Then compares logical reads of a deep keyset page against the same page fetched with OFFSET.
. "$PSScriptRoot\_common.ps1"

$pageSize = 100
$existing = @(Invoke-Sql 'SELECT id FROM dbo.tickets ORDER BY id;' | Where-Object { $_ -match '^\d+$' } | ForEach-Object { [long]$_ })

$seen = New-Object 'System.Collections.Generic.HashSet[long]'
$duplicates = 0
$pages = 0
$inserted = 0
$cursor = $null
do {
    $path = "/tickets?limit=$pageSize"
    if ($cursor) { $path += "&cursor=$cursor" }
    $page = (Invoke-Api GET $path).Body | ConvertFrom-Json
    foreach ($item in $page.items) {
        if (-not $seen.Add([long]$item.id)) { $duplicates++ }
    }
    $pages++
    # Every 10 pages, insert a ticket mid-walk to show the cursor is stable under writes.
    if ($pages % 10 -eq 0) {
        [void](Invoke-Api POST '/tickets' "{`"title`":`"inserted during walk, page $pages`"}")
        $inserted++
    }
    $cursor = $page.nextCursor
} while ($cursor)

$missing = @($existing | Where-Object { -not $seen.Contains($_) }).Count

# Deep page: the rows after the 9,000th row, keyset vs OFFSET, same ORDER BY.
$anchor = (Invoke-Sql 'SELECT CONVERT(varchar(30), created_at, 126) + ''|'' + CAST(id AS varchar(20)) FROM dbo.tickets ORDER BY created_at, id OFFSET 8999 ROWS FETCH NEXT 1 ROWS ONLY;' | Select-Object -First 1).Trim()
$anchorTime, $anchorId = $anchor.Split('|')

function Get-LogicalReads([string]$Query) {
    Push-Location $script:RepoRoot
    try {
        $out = docker compose exec -T sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P 'Helpdesk_Dev_Pass1' -d helpdesk -Q "SET NOCOUNT ON; SET STATISTICS IO ON; $Query"
    } finally { Pop-Location }
    $line = $out | Where-Object { $_ -match "Table 'tickets'" } | Select-Object -First 1
    if ($line -match 'logical reads (\d+)') { return [int]$Matches[1] }
    return -1
}

$keysetReads = Get-LogicalReads "SELECT TOP (100) id, title, status, created_at FROM dbo.tickets WHERE created_at > '$anchorTime' OR (created_at = '$anchorTime' AND id > $anchorId) ORDER BY created_at, id;"
$offsetReads = Get-LogicalReads "SELECT id, title, status, created_at FROM dbo.tickets ORDER BY created_at, id OFFSET 9000 ROWS FETCH NEXT 100 ROWS ONLY;"

$lines = @(
    "walk.ps1 against $script:BaseUrl at $((Get-Date).ToUniversalTime().ToString('u'))",
    '',
    "tickets before the walk: $($existing.Count)",
    "page size: $pageSize, pages walked: $pages",
    "tickets inserted during the walk: $inserted",
    "distinct tickets seen: $($seen.Count)",
    "duplicates: $duplicates",
    "pre-existing tickets missed: $missing",
    '',
    'page after row 9,000 (100 rows), logical reads on dbo.tickets:',
    "  keyset (WHERE created_at/id > cursor): $keysetReads",
    "  OFFSET 9000 ROWS FETCH NEXT 100:       $offsetReads"
)
Write-Evidence 'walk.txt' $lines

if ($duplicates -ne 0 -or $missing -ne 0) { exit 1 }

# Shared helpers for the demo scripts. Works in Windows PowerShell 5.1 and PowerShell 7.
# Uses System.Net.Http.HttpClient directly so non-2xx responses are returned, not thrown.

Add-Type -AssemblyName System.Net.Http

$script:BaseUrl = if ($env:HELPDESK_URL) { $env:HELPDESK_URL } else { 'http://localhost:5001' }
$script:Client = New-Object System.Net.Http.HttpClient
$script:Client.BaseAddress = New-Object System.Uri($script:BaseUrl)
$script:RepoRoot = Split-Path -Parent $PSScriptRoot

function New-Request {
    param(
        [string]$Method,
        [string]$Path,
        [object]$Body,
        [string]$ContentType = 'application/json',
        [hashtable]$Headers = @{}
    )
    $request = New-Object System.Net.Http.HttpRequestMessage((New-Object System.Net.Http.HttpMethod($Method)), $Path)
    if ($null -ne $Body) {
        $request.Content = New-Object System.Net.Http.StringContent($Body, [System.Text.Encoding]::UTF8)
        $request.Content.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::Parse($ContentType)
    }
    foreach ($name in $Headers.Keys) {
        [void]$request.Headers.TryAddWithoutValidation($name, [string]$Headers[$name])
    }
    return $request
}

function ConvertTo-Result {
    param([System.Net.Http.HttpResponseMessage]$Response)
    $etag = $null
    if ($Response.Headers.ETag) { $etag = $Response.Headers.ETag.ToString() }
    $contentType = $null
    if ($Response.Content.Headers.ContentType) { $contentType = $Response.Content.Headers.ContentType.MediaType }
    [pscustomobject]@{
        Status      = [int]$Response.StatusCode
        ContentType = $contentType
        ETag        = $etag
        Body        = $Response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    }
}

function Invoke-Api {
    param(
        [string]$Method,
        [string]$Path,
        [object]$Body,
        [string]$ContentType = 'application/json',
        [hashtable]$Headers = @{}
    )
    $request = New-Request -Method $Method -Path $Path -Body $Body -ContentType $ContentType -Headers $Headers
    return ConvertTo-Result $script:Client.SendAsync($request).GetAwaiter().GetResult()
}

function Invoke-Sql {
    # Runs T-SQL inside the SQL Server container, so no local sqlcmd install is needed.
    param([string]$Query)
    Push-Location $script:RepoRoot
    try {
        $output = docker compose exec -T sql /opt/mssql-tools18/bin/sqlcmd -C -S localhost -U sa -P 'Helpdesk_Dev_Pass1' -d helpdesk -h -1 -W -b -Q "SET NOCOUNT ON; $Query"
        if ($LASTEXITCODE -ne 0) { throw "sqlcmd failed: $output" }
        return $output
    }
    finally { Pop-Location }
}

function Wait-ForHealth {
    param([int]$TimeoutSeconds = 60)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        try {
            if ((Invoke-Api GET '/health').Status -eq 200) { return }
        } catch { }
        Start-Sleep -Milliseconds 500
    }
    throw "API did not become healthy within $TimeoutSeconds s."
}

function Write-Evidence {
    # Prints lines and saves them to evidence/<name>, so the committed file is exactly what the script printed.
    param([string]$Name, [string[]]$Lines)
    $Lines | ForEach-Object { Write-Host $_ }
    $dir = Join-Path $script:RepoRoot 'evidence'
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
    [System.IO.File]::WriteAllLines((Join-Path $dir $Name), [string[]]$Lines, (New-Object System.Text.UTF8Encoding($false)))
}

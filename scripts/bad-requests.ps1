# Sends 8 bad requests and shows that every one comes back as application/problem+json.
# The forced 500 needs the fault route:
#   docker compose -f docker-compose.yml -f docker-compose.fault.yml up -d
. "$PSScriptRoot\_common.ps1"

$created = Invoke-Api POST '/tickets' '{"title":"target for the wrong-method case"}'
$id = ($created.Body | ConvertFrom-Json).id

$cases = @(
    @{ Name = 'empty body';             Method = 'POST';  Path = '/tickets';     Body = '';                                 Type = 'application/json' },
    @{ Name = 'malformed JSON';         Method = 'POST';  Path = '/tickets';     Body = '{"title": ';                       Type = 'application/json' },
    @{ Name = 'ticket does not exist';  Method = 'GET';   Path = '/tickets/999999999'; Body = $null;                        Type = $null },
    @{ Name = 'wrong JSON type';        Method = 'POST';  Path = '/tickets';     Body = '{"title": 123}';                   Type = 'application/json' },
    @{ Name = 'unknown status value';   Method = 'POST';  Path = '/tickets';     Body = '{"title":"x","status":"bogus"}';   Type = 'application/json' },
    @{ Name = 'wrong HTTP method';      Method = 'PATCH'; Path = "/tickets/$id"; Body = '{}';                               Type = 'application/json' },
    @{ Name = 'unsupported media type'; Method = 'POST';  Path = '/tickets';     Body = 'title=x';                          Type = 'text/plain' },
    @{ Name = 'forced server error';    Method = 'GET';   Path = '/fault';       Body = $null;                              Type = $null }
)

$lines = @("bad-requests.ps1 against $script:BaseUrl at $((Get-Date).ToUniversalTime().ToString('u'))", '')
$lines += '{0,-24} {1,-6} {2,-8} {3}' -f 'case', 'method', 'status', 'content-type'
$allProblem = $true
foreach ($case in $cases) {
    if ($null -eq $case.Type) {
        $result = Invoke-Api $case.Method $case.Path
    } else {
        $result = Invoke-Api $case.Method $case.Path $case.Body $case.Type
    }
    if ($result.ContentType -ne 'application/problem+json') { $allProblem = $false }
    $lines += '{0,-24} {1,-6} {2,-8} {3}' -f $case.Name, $case.Method, $result.Status, $result.ContentType
}
$lines += ''
$lines += "all 8 returned application/problem+json: $allProblem"

Write-Evidence 'bad-requests.txt' $lines
if (-not $allProblem) { exit 1 }

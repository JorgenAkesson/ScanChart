param([string]$BaseUrl = 'http://127.0.0.1:5080', [switch]$LiveBrowser)
$ErrorActionPreference = 'Stop'
function Expect-Status($Path, $Method, $Body, $Expected, $Headers = @{}) {
    $args = @{ Uri = "$BaseUrl$Path"; Method = $Method; SkipHttpErrorCheck = $true; Headers = $Headers }
    if ($Body) { $args.Body = $Body; $args.ContentType = 'application/json' }
    $response = Invoke-WebRequest @args
    if ($response.StatusCode -ne $Expected) { throw "$Method $Path expected $Expected, got $($response.StatusCode): $($response.Content)" }
    Write-Output "PASS: $Method $Path returns $Expected."
}
if ((Invoke-RestMethod "$BaseUrl/api/health").status -ne 'ok') { throw 'Health failed.' }
Expect-Status '/api/browser/command' 'POST' '{"command":"NotACommand"}' 400
Expect-Status '/api/browser/command' 'POST' '{"command":99}' 400
Expect-Status '/api/browser/command' 'POST' '{}' 400
Expect-Status '/api/browser/open' 'POST' $null 403 @{ Origin = 'https://example.org' }
Expect-Status '/api/charts' 'POST' '{}' 404
if (!(Invoke-RestMethod "$BaseUrl/openapi/v1.json").paths.'/api/browser/command') { throw 'OpenAPI command missing.' }
if ($LiveBrowser) {
    try {
        $before = Invoke-RestMethod "$BaseUrl/api/browser"
        if (!$before.isOpen -or !$before.scale) { throw 'Open the chart and dismiss overlays before running live checks.' }
        if ($before.coordinates.status -ne 'available' -or !$before.coordinates.observedAt) {
            throw 'Experimental corner coordinates must be available before live verification.'
        }
        $snapshot = Invoke-WebRequest "$BaseUrl/api/browser/snapshot" -Method Post
        $signature = @(137, 80, 78, 71, 13, 10, 26, 10)
        if ($snapshot.Headers.'Content-Type' -notmatch 'image/png' -or $snapshot.Content.Length -lt 24) {
            throw 'Snapshot is not a nonempty PNG response.'
        }
        for ($i = 0; $i -lt $signature.Count; $i++) {
            if ($snapshot.Content[$i] -ne $signature[$i]) { throw 'Invalid PNG signature.' }
        }
        Write-Output 'PASS: Screenshot returns a PNG image.'
        $after = Invoke-RestMethod "$BaseUrl/api/browser/command" -Method Post -ContentType 'application/json' -Body '{"command":"ZoomIn"}'
        Start-Sleep -Seconds 2
        $after = Invoke-RestMethod "$BaseUrl/api/browser"
        if (!$after.isOpen -or $after.coordinates.status -ne 'available' -or
            ($after.coordinates.corners | ConvertTo-Json -Compress) -eq ($before.coordinates.corners | ConvertTo-Json -Compress)) {
            throw 'Screen corner coordinates did not change after zoom-in.'
        }
        Write-Output 'PASS: Actual chart zoom updated screen-corner coordinates.'
        foreach ($command in @('ZoomOut', 'North', 'South', 'East', 'West')) {
            $before = Invoke-RestMethod "$BaseUrl/api/browser"
            $result = Invoke-RestMethod "$BaseUrl/api/browser/command" -Method Post -ContentType 'application/json' -Body "{`"command`":`"$command`"}"
            Start-Sleep -Seconds 2
            $result = Invoke-RestMethod "$BaseUrl/api/browser"
            if (!$result.isOpen -or $result.coordinates.status -ne 'available' -or
                ($result.coordinates.corners | ConvertTo-Json -Compress) -eq ($before.coordinates.corners | ConvertTo-Json -Compress)) {
                throw "$command did not update the corner coordinates."
            }
            Write-Output "PASS: $command updated screen-corner coordinates."
        }
    } finally { Expect-Status '/api/browser' 'DELETE' $null 204 }
} else {
    $closed = Invoke-RestMethod "$BaseUrl/api/browser"
    if ($closed.isOpen) { throw 'Close the owned chart window before running non-live checks.' }
    if ($closed.coordinates.status -ne 'closed' -or $closed.coordinates.corners -or $closed.coordinates.observedAt) {
        throw 'Closed window must not retain corner coordinates.'
    }
    Expect-Status '/api/browser/command' 'POST' '{"command":"ZoomIn"}' 409
    Expect-Status '/api/browser/snapshot' 'POST' $null 409
    Expect-Status '/api/browser' 'DELETE' $null 204
}

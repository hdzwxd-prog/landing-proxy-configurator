# Numeric IPv4 endpoints avoid DNS and the NetTCPIP provider's startup cost.
function Get-RouteTcpRows {
    $rows = & "$env:WINDIR\System32\netstat.exe" -ano -p tcp
    if ($LASTEXITCODE -ne 0 -or !$rows) { throw 'Cannot read TCP listeners' }
    return $rows
}

function Get-RouteListener([int]$Port) {
    # The remote endpoint of a listening IPv4 socket is 0.0.0.0:0.
    # Do not depend on a localized spelling of LISTENING.
    $pattern = '^\s*TCP\s+(127\.0\.0\.1|0\.0\.0\.0):' + $Port + '\s+0\.0\.0\.0:0\s+\S+\s+(\d+)\s*$'
    $rows = @(Get-RouteTcpRows)
    $found = @($rows -match $pattern)
    if (!$found.Count) { return }
    if ($found.Count -ne 1 -or $found[0] -notmatch $pattern -or $Matches[1] -ne '127.0.0.1') {
        throw 'Unexpected port owner; refused.'
    }
    return [pscustomobject]@{ OwningProcess = [int]$Matches[2] }
}

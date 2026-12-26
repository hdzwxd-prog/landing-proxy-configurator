[CmdletBinding()]
param([switch]$SkipNetwork)
$ErrorActionPreference='Stop'
$strict=Join-Path $env:USERPROFILE '.ssh\GermanyRouter\StrictGermany'
$path=Join-Path $strict 'config.json'
. (Join-Path $strict 'RouteListener.ps1')
try {
    $config=Get-Content -LiteralPath $path -Raw | ConvertFrom-Json -ErrorAction Stop
    $server=@($config.proxies|Where-Object name -eq $config.rules[0].Substring(6))
    $up=@($config.proxies|Where-Object name -eq 'STRICT-UPSTREAM')
    if($config.'mixed-port' -ne 18485 -or @($config.rules).Count -ne 1 -or $server.Count -ne 1 -or
        $server[0].server -notin @('192.248.188.234','212.121.132.230') -or $server[0].type -notin @('ssh','vless') -or
        $server[0].'dialer-proxy' -ne 'STRICT-UPSTREAM' -or $up.Count -ne 1 -or $up[0].server -ne '127.0.0.1'){
        throw 'Unexpected selection'
    }
    $port=[int]$up[0].port
} catch {throw 'Cannot confirm the selected application proxy'}
$entry=Get-RouteListener 18485
$first=Get-RouteListener $port
$active=$false
if($entry){
    $active=(Get-Process -Id $entry.OwningProcess).Path -eq (Join-Path $strict 'strict-germany-core.exe')
}
$ui=$null
try {$ui=(& (Join-Path $PSScriptRoot 'Set-EdgeSession.ps1') -Action status)|ConvertFrom-Json} catch {}
[pscustomobject]@{
    checkedAt=(Get-Date -Format o)
    appPort=18485
    expectedOwner=$active
    upstreamPort=$port
    upstreamListening=[bool]$first
    target=$server[0].server
    transport=$server[0].type
    transportPort=$server[0].port
    lastUiResult=$ui.exitText
    verifiedByUi=$ui.verified
    failedRounds=$ui.healthFailures
    repairAttempts=$ui.repairAttempts
} | Format-List
if($SkipNetwork){return}
if(!$active -or !$first){throw 'Missing or unexpected proxy listener'}
& (Join-Path $strict 'Start-StrictGermany.ps1') -CheckOnly

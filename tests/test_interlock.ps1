# Exercise the production stop marker and candidate errors in a private profile.
$ErrorActionPreference='Stop'
$repo=Join-Path $PSScriptRoot '..\strict'
$work=Join-Path ([IO.Path]::GetTempPath()) ('landing-guard-'+[guid]::NewGuid().ToString('N'))
$previous=$env:USERPROFILE
try {
    $env:USERPROFILE=$work
    $dir=Join-Path $work '.ssh\GermanyRouter\StrictGermany'
    New-Item -ItemType Directory -Path $dir -Force|Out-Null
    foreach($script in 'Set-StrictUpstream.ps1','Start-StrictGermany.ps1','Repair-StrictGermany.ps1'){
        Copy-Item -LiteralPath (Join-Path $repo $script) -Destination $dir
    }
    Set-Content "$dir\RouteListener.ps1" 'function Get-RouteListener($port){if($port -eq 18485){return};throw "must not contact external service"}'
    Set-Content "$dir\RouteCandidate.ps1" 'function Select-VerifiedNode {throw $scriptedError}'
    $path="$dir\config.json"
    $cfg=@{'mixed-port'=18485;'bind-address'='127.0.0.1';mode='rule';'allow-lan'=$false;
      rules=@('MATCH,Germany-VLESS');proxies=@(
        @{name='STRICT-UPSTREAM';type='http';server='127.0.0.1';port=7892},
        @{name='Germany-VLESS';type='vless';port=443;server='192.248.188.234';'dialer-proxy'='STRICT-UPSTREAM'})}
    $cfg|ConvertTo-Json -Depth 8|Set-Content $path
    $hash=(Get-FileHash $path).Hash
    $stamp=[IO.File]::GetLastWriteTimeUtc($path).Ticks
    New-Item -ItemType File -Path "$work\.ssh\id_rsa"|Out-Null
    '212.121.132.230 ssh-ed25519 AAAA'|Set-Content "$work\.ssh\known_hosts" -Encoding ASCII
    Set-Content "$dir\enabled.txt" 'true'
    Set-Content "$dir\upstream-choice.txt" 'wanda'
    Set-Content "$dir\exit-blocked.txt" 'blocked'
    function Stop-Process {throw 'unexpected process stop'}
    function Start-Process {throw 'unexpected process start'}
    foreach($scriptedError in 'PREFLIGHT_UPSTREAM','PREFLIGHT_UNREACHABLE','PREFLIGHT_IP_MISMATCH'){
        try {& "$dir\Set-StrictUpstream.ps1" -Choice clash -Endpoint '127.0.0.1:7980' -ExitServer ssh;throw 'rejection absent'}
        catch {if($_.Exception.Message -ne $scriptedError){throw}}
        if((Get-FileHash $path).Hash -ne $hash -or (Test-Path "$path.pending") -or
           (Get-Content "$dir\upstream-choice.txt") -ne 'wanda' -or !(Test-Path "$dir\exit-blocked.txt")){
            throw 'Failure changed durable state'
        }
    }
    try {& "$dir\Start-StrictGermany.ps1" -CheckOnly;throw 'CLI not locked'}
    catch {if($_.Exception.Message -ne 'Landing stopped or locked'){throw}}
    try {& "$dir\Repair-StrictGermany.ps1" -ExpectedOwner 0 -Stamp $stamp;throw 'Recovery not locked'}
    catch {if($_.Exception.Message -ne 'Selection changed'){throw}}
    'PASS: three failed switches preserve selection, persistent lock blocks restart and CLI'
} finally {
    $env:USERPROFILE=$previous
    $resolved=[IO.Path]::GetFullPath($work)
    if($resolved.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\landing-guard-')){
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\strict\RouteCandidate.ps1')
$source=[pscustomobject]@{port=7980}
$ssh=[pscustomobject]@{server='192.248.188.234';type='ssh'}
$nas=[pscustomobject]@{server='212.121.132.230';type='ssh'}
$tls=[pscustomobject]@{
    name='Germany-VLESS';type='vless';network='ws';tls=$true;port=443;server='192.248.188.234'
    servername='test.invalid';uuid='test';'ws-opts'=@{path='/';headers=@{Host='test.invalid'}}
    'dialer-proxy'='STRICT-UPSTREAM';'skip-cert-verify'=$false
}
$safe=Get-VultrTlsNode $tls '.'
if($safe.server -ne $ssh.server -or $safe.'dialer-proxy' -ne 'STRICT-UPSTREAM'){throw 'Unexpected TLS candidate'}
$tls.'skip-cert-verify'=$true
try {Get-VultrTlsNode $tls '.';throw 'Unverified TLS allowed'} catch {if($_.Exception.Message -ne 'Invalid TLS profile'){throw}}
function Get-RouteListener($Port) {
    if($Port -ne 7980){throw 'Unexpected port'}
    [pscustomobject]@{OwningProcess=$script:owner}
}
function Test-DestinationBinding($Source,$Target){return ($case -ne 'dns' -or $Target.type -ne 'vless')}
function Test-RouteCandidate($Directory,$Source,$Target){
    $script:attempts+=$Target.type
    if($case -eq 'mismatch'){throw 'PREFLIGHT_IP_MISMATCH'}
    if($case -eq 'replaced'){$script:owner=13}
    return $Target.type -eq 'ssh' -and $case -ne 'unreachable'
}
foreach($case in 'alternate','mismatch','replaced','unreachable','dns'){
    $script:owner=12
    $script:attempts=@()
    $options=if($case -eq 'dns'){@($safe)}elseif($case -eq 'unreachable'){@($nas)}else{@($safe,$ssh)}
    $result=try{(Select-VerifiedNode '.' $source $options).type}catch{$_.Exception.Message}
    $expected=@{dns='PREFLIGHT_DNS';alternate='ssh';mismatch='PREFLIGHT_IP_MISMATCH';replaced='PREFLIGHT_UPSTREAM';unreachable='PREFLIGHT_UNREACHABLE'}
    if($result -ne $expected[$case]){throw "Unexpected outcome $case $result"}
    $order=@{dns='';alternate='vless,ssh';mismatch='vless';replaced='vless,ssh';unreachable='ssh'}
    if(($script:attempts -join ',') -ne $order[$case]){throw "Unexpected attempts $case"}
}
'PASS: TLS validation, same-server transport, mismatch, changed upstream and unavailable NAS'

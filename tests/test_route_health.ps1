param([string]$Binary=(Join-Path $PSScriptRoot '..\bin\LandingProxyConfigurator.exe'))
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFile((Resolve-Path $Binary).Path)
$health=$assembly.GetType('GermanyProxyManager.RouteHealth')
$policy=[Activator]::CreateInstance($health,$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$now=[DateTime]::UtcNow
function Check-Round($route,$time,$match,$fault,$expected){
    $actual=$health.GetMethod('Record',$flags).Invoke($policy,@($route,$now.AddSeconds($time),$match,$fault))
    if($actual -ne $expected){throw "Policy mismatch at $time"}
}
Check-Round A 0 $true $false $false
if($health.GetProperty('NextCheck',$flags).GetValue($policy,$null) -ne $now.AddSeconds(30)){throw 'Probe period'}
Check-Round A 30 $false $true $false
Check-Round A 36 $true $false $false
Check-Round A 66 $false $true $false
Check-Round B 72 $false $true $false
Check-Round B 78 $false $true $true
Check-Round B 93 $false $true $false
$health.GetMethod('Reset',$flags).Invoke($policy,@('B2',$true))
Check-Round B2 99 $false $true $false
Check-Round B2 105 $false $true $false
Check-Round B2 140 $false $true $true
Check-Round B2 205 $false $true $false
Check-Round B2 220 $true $false $false
Check-Round B2 250 $true $false $false
Check-Round B2 280 $true $false $false
Check-Round B2 310 $false $true $false
Check-Round B2 316 $false $false $false
Check-Round B2 330 $false $true $false
Check-Round B2 336 $false $true $true
'PASS: two rounds, transient recovery, stale route, cooldown, success reset and mismatched IP'

$work=Join-Path $env:TEMP ('landing-repair-test-'+[guid]::NewGuid().ToString('N'))
$saved=$env:USERPROFILE
try {
    $env:USERPROFILE=$work
    $root=Join-Path $work '.ssh\GermanyRouter\StrictGermany'
    New-Item -ItemType Directory -Path $root -Force|Out-Null
    Copy-Item (Join-Path $PSScriptRoot '..\strict\Repair-StrictGermany.ps1') $root
    Set-Content "$root\RouteListener.ps1" 'function Get-RouteListener($port){[pscustomobject]@{OwningProcess=$mockId}}'
    Set-Content "$root\Start-StrictGermany.ps1" 'param([switch]$VerifyInManager) "restart"'
    $path=Join-Path $root 'config.json'
    $cfg=@{'mixed-port'=18485;'bind-address'='127.0.0.1';mode='rule';rules=@('MATCH,Germany-VLESS')
      proxies=@(@{name='STRICT-UPSTREAM';type='http';server='127.0.0.1';port=7892},
                @{name='Germany-VLESS';server='192.248.188.234';'dialer-proxy'='STRICT-UPSTREAM'})}
    $cfg|ConvertTo-Json -Depth 8|Set-Content $path
    $stamp=[IO.File]::GetLastWriteTimeUtc($path).Ticks
    $mockId=42
    function Get-Process { [pscustomobject]@{Path="$root\strict-germany-core.exe";HasExited=$false} |
      Add-Member -MemberType ScriptMethod -Name WaitForExit -Value {return $true} -PassThru }
    function Stop-Process {param($InputObject,$ErrorAction) 'stopped' }
    foreach($case in 'disabled','stamp','owner','valid'){
        Set-Content "$root\enabled.txt" ($case -ne 'disabled').ToString().ToLowerInvariant()
        $expectedOwner=if($case -eq 'owner'){43}else{42}
        $expectedStamp=if($case -eq 'stamp'){$stamp-1}else{$stamp}
        $result=@()
        try {
            $result=@(& "$root\Repair-StrictGermany.ps1" -ExpectedOwner $expectedOwner -Stamp $expectedStamp -VerifyInManager)
        } catch {
            if($case -eq 'valid' -or $_.Exception.Message -notmatch 'Selection changed|Listener changed'){throw}
            continue
        }
        if($case -ne 'valid' -or ($result -join ',') -ne 'stopped,restart'){throw "Unexpected repair: $case"}
    }
    'PASS: disabled, selection changed, PID changed, same-route repair'
} finally {
    $env:USERPROFILE=$saved
    if([IO.Path]::GetFullPath($work).StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\landing-repair-test-')){
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}

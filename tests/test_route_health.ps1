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
function Check-Decision($route,$time,$fresh,$down,$expected){
    $actual=$health.GetMethod('ConfirmRepair',$flags).Invoke($policy,@($route,$now.AddSeconds($time),$fresh,$down))
    if($actual -ne $expected){throw "Repair mismatch at $time"}
}
function Assert-Field($name,$expected){
    if($health.GetProperty($name,$flags).GetValue($policy,$null) -ne $expected){throw "Unexpected $name"}
}
Check-Round A 0 $true $false $false
Assert-Field NextCheck ($now.AddSeconds(20))
Check-Round A 20 $false $true $false
Assert-Field NextCheck ($now.AddSeconds(23))
Check-Round A 23 $true $false $false
Check-Round A 43 $false $true $false
Check-Round B 46 $false $true $false
foreach($time in 49,64,79,94,109){
    Check-Round B $time $false $true $true
    Check-Decision B $time $false $true $false
    Assert-Field Attempts 0
    Check-Round B ($time+6) $false $true $false
}
Check-Round B 124 $false $true $true
Check-Decision A 125 $true $true $false
Check-Decision B 125 $true $false $false
Check-Decision B 125 $true $true $true
Assert-Field Attempts 1
Assert-Field NextRepair ($now.AddSeconds(155))
$health.GetMethod('Reset',$flags).Invoke($policy,@('B2',$true))
Check-Round B2 127 $true $false $false
Assert-Field NextCheck ($now.AddSeconds(133))
Check-Round B2 133 $false $true $false
Check-Round B2 136 $false $true $false
Check-Decision B2 136 $true $true $false
Check-Round B2 155 $false $true $true
Check-Decision B2 156 $true $true $true
Assert-Field NextRepair ($now.AddSeconds(216))
foreach($time in 160,166,172){Check-Round B2 $time $true $false $false}
Assert-Field Attempts 0
Check-Round B2 192 $false $true $false
Check-Round B2 195 $false $false $false
Check-Decision B2 195 $true $true $false
'PASS: independent trial/restart budgets, transient failures, stale routes, recovery and mismatch'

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

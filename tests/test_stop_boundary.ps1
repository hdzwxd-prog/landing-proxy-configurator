$ErrorActionPreference='Stop'
$root=Join-Path $env:TEMP ('landing-stop-test-'+[guid]::NewGuid().ToString('N'))
$oldProfile=$env:USERPROFILE
New-Item -ItemType Directory -Path (Join-Path $root '.ssh\GermanyRouter') -Force|Out-Null
try {
    $env:USERPROFILE=$root
    $strict=Join-Path $root '.ssh\GermanyRouter\StrictGermany'
    New-Item -ItemType Directory -Path $strict | Out-Null
    $script=Join-Path $PSScriptRoot '..\strict\Set-StrictUpstream.ps1'
    Set-Content (Join-Path $strict 'enabled.txt') 'true'
    Set-Content (Join-Path $strict 'upstream-choice.txt') 'wanda'
    function Stop-Process {throw 'Unexpected real process stop'}
    function New-ItemProperty {throw 'System registry mutation is forbidden'}
    function Set-ItemProperty {throw 'System registry mutation is forbidden'}
    Copy-Item $script $strict
    $script=Join-Path $strict 'Set-StrictUpstream.ps1'
    $helper=Join-Path $PSScriptRoot '..\strict\RouteListener.ps1'
    $functions=Get-Content -LiteralPath $helper -Raw
    $functions.Substring($functions.IndexOf('function Get-RouteListener')) | Set-Content (Join-Path $strict 'RouteListener.ps1')
    function Get-RouteTcpRows {
        '  TCP  127.0.0.1:184850  0.0.0.0:0  LISTENING  106'
        '  TCP  127.0.0.1:18485  127.0.0.1:32123  ESTABLISHED  107'
        if($foreign){"  TCP  127.0.0.1:18485  0.0.0.0:0  LISTENING  $PID"}
    }
    $foreign=$true
    $rejected=$false
    try{& $script -Stop}catch{$rejected=$_.Exception.Message -match 'Unexpected port owner'}
    if(-not $rejected){throw 'Unexpected owner was accepted'}
    $foreign=$false
    & $script -Stop
    if((Get-Content (Join-Path $strict 'enabled.txt')) -ne 'false'){throw 'Stop state was not saved'}
    if((Get-Content (Join-Path $strict 'upstream-choice.txt')) -ne 'wanda'){throw 'Upstream changed'}
    'PASS: one endpoint, reject foreign owner, stop without changing upstream'
} finally {
    $env:USERPROFILE=$oldProfile
    $resolved=[IO.Path]::GetFullPath($root)
    if(-not $resolved.StartsWith([IO.Path]::GetFullPath($env:TEMP).TrimEnd('\')+'\landing-stop-test-')){throw 'Unexpected test directory'}
    Remove-Item -LiteralPath $resolved -Recurse -Force
}

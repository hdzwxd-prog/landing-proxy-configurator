$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\strict\RouteListener.ps1')
function Get-RouteTcpRows { $rowsForTest }
$rowsForTest=@(' TCP 127.0.0.1:18485 127.0.0.1:52299 ESTABLISHED 12',
    ' TCP 127.0.0.1:1848 0.0.0.0:0 LISTENING 78',
    ' TCP 127.0.0.2:18485 0.0.0.0:0 LISTENING 64')
if(Get-RouteListener 18485){throw 'Wrong socket accepted'}
$valid=' TCP   127.0.0.1:18485   0.0.0.0:0   LOCALIZED_STATE    5678 '
$rowsForTest+=$valid
if((Get-RouteListener 18485).OwningProcess -ne 5678){throw 'Expected loopback listener was missed'}
foreach($conflict in @(' TCP 0.0.0.0:18485 0.0.0.0:0 LISTENING 56',$valid)){
    $rowsForTest=@($valid,$conflict)
    $blocked=$false
    try{Get-RouteListener 18485 | Out-Null}catch{$blocked=$_.Exception.Message -like 'Unexpected port owner*'}
    if(!$blocked){throw 'Ambiguous owner accepted'}
}
'PASS: exact local socket, independent of language, ambiguous owners rejected'

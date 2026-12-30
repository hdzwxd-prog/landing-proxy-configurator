# Offline except for loopback traffic. Run in Windows PowerShell, without installing the application.
$ErrorActionPreference='Stop'
Push-Location (Split-Path $PSScriptRoot)
try {
& .\Build.ps1
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /main:RouteStateTests /out:bin\RouteStateTests.exe /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Net.Http.dll GermanyProxyManager.cs StrictPanel.cs EdgeExitProbe.cs EdgeSessionControl.cs EdgeSessionLease.cs ExitChecks.cs RouteState.cs RouteHealth.cs tests\RouteStateTests.cs
if($LASTEXITCODE){throw 'Route test build'}
& .\bin\RouteStateTests.exe
if($LASTEXITCODE){throw 'Route state regression'}
$ErrorActionPreference='Stop'
foreach($n in 'test_interlock','test_route_listener','test_diagnosis','test_route_candidate','test_route_health','test_stop_boundary','test_vultr_transport','test_exit_timeout'){
    $result=& powershell.exe -NoProfile -NonInteractive -File ".\tests\$n.ps1" 2>&1
    if($LASTEXITCODE){$result|Select-Object -First 4;throw "Failed $n"}
    Write-Output "PASS $n"
}
foreach($n in 'test_no_system_proxy_writes','test_protected_login','test_strict_config'){
    & python ".\tests\$n.py"
    if($LASTEXITCODE){throw "Failed $n"}
}
node --test tests/test_edge_background.mjs tests/test_edge_session.mjs | Select-Object -Last 9
if($LASTEXITCODE){throw 'edge failed'}
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /out:bin\EdgeLeaseTest.exe /r:System.Web.Extensions.dll EdgeSessionLease.cs tests\EdgeLeaseTest.cs
if($LASTEXITCODE){throw 'Edge lease build'}
& .\bin\EdgeLeaseTest.exe
if($LASTEXITCODE){throw 'Edge lease failed'}
python tests/test_chain_faults.py
if($LASTEXITCODE){throw 'Loopback fault injection failed'}
} finally { Pop-Location }

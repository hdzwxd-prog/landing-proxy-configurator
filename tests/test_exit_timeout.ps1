param([string]$Binary=(Join-Path $PSScriptRoot '..\bin\LandingProxyConfigurator.exe'))
$ErrorActionPreference='Stop'
$asm=[Reflection.Assembly]::LoadFile((Resolve-Path $Binary).Path)
$form=$asm.GetType('GermanyProxyManager.MainForm')
$probe=$form.GetMethod('CheckExit',[Reflection.BindingFlags]'NonPublic,Static')
$exe=[Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
$loop=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
try {
    $loop.Start()
    $port=$loop.LocalEndpoint.Port
    $timer=[Diagnostics.Stopwatch]::StartNew()
    $result=$probe.Invoke($null,@($port,$exe,'test',[Threading.CancellationToken]::None))
    $elapsed=$timer.Elapsed.TotalSeconds
    $count=0
    while($loop.Pending()){
        $loop.AcceptTcpClient().Dispose()
        $count++
    }
    $unreachable=$result.GetType().GetField('Unreachable',[Reflection.BindingFlags]'NonPublic,Instance')
    if(!$unreachable.GetValue($result) -or $count -ne 2 -or $elapsed -gt 14){
        throw "Probe timing or classification incorrect ($count requests, $elapsed seconds)"
    }
    "PASS: two silent destinations in $([Math]::Round($elapsed,2)) seconds"
} finally {$loop.Stop()}

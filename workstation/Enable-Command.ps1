$ErrorActionPreference='Stop'
$bin='C:\Xiangdong\ClaudeLanding\bin'
$reg=Get-Item HKCU:\Environment
$prior=$reg.GetValue('Path','',[Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
$parts=@($prior.Split(';')|Where-Object {$_ -and $_.TrimEnd('\') -ne $bin})
$path=(@($bin)+$parts) -join ';'
if($path -ne $prior){
    $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Environment',$true)
    try {$key.SetValue('Path',$path,[Microsoft.Win32.RegistryValueKind]::ExpandString)}
    finally {$key.Dispose()}
}
$env:Path=$bin+';'+$env:Path
if((Get-Command claude).Source -ne "$bin\Claude.cmd"){throw 'Command resolution did not select the secured launcher'}
Write-Output 'Launcher registered for new SSH sessions'

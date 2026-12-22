param([switch]$NoDialog)
$ErrorActionPreference = 'Stop'
try {
    $strict=Join-Path $PSScriptRoot 'StrictGermany\Start-StrictApp.ps1'
    if(Test-Path (Join-Path $PSScriptRoot 'StrictGermany\isolation-install.json')){
        & $strict -App Claude -NoDialog
        exit $LASTEXITCODE
    }
    throw '未找到应用隔离记录，已取消启动。'
} catch {
    if ($NoDialog) { throw }
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($_.Exception.Message,'Claude 客户端 · 落地代理','OK','Warning') | Out-Null
    exit 1
}

param(
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9-]{1,18}$')][string]$UserName,
    [Parameter(Mandatory)][string]$PublicKeyFile
)
$ErrorActionPreference = 'Stop'
$publicKey = (Get-Content -LiteralPath $PublicKeyFile -Raw).Trim()
if ($publicKey -notmatch '^ssh-ed25519 [A-Za-z0-9+/]{68}(?: [^\r\n]+)?$') { throw 'Expected one Ed25519 public key.' }
$description = 'Personal SSH identity for protected Claude CLI'
$runtime = 'C:\Xiangdong\ClaudeLanding'
$client = Join-Path $env:ProgramFiles "ClaudeLandingA6000\personal-$UserName"
$app = Join-Path $runtime 'claude.exe'
& "$runtime\WorkstationNetworkLock.exe" verify --app $app 28485 | Out-Null
if ($LASTEXITCODE) { throw 'Network protection is missing for the installed CLI.' }
$user = Get-LocalUser -Name $UserName -ErrorAction SilentlyContinue
if (-not $user) {
    $bytes = New-Object byte[] 32
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    $password = ConvertTo-SecureString ([Convert]::ToBase64String($bytes)+'!aA9') -AsPlainText -Force
    try {
        $user = New-LocalUser $UserName -Password $password -Description $description -PasswordNeverExpires
    } finally { $password.Dispose(); [Array]::Clear($bytes,0,$bytes.Length) }
}
if ($user.Description -ne $description -or -not $user.Enabled) { throw 'Existing Windows identity is unrelated or disabled.' }
$sid = $user.SID.Value
$admins = Get-LocalGroup -SID 'S-1-5-32-544'
$users = Get-LocalGroup -SID 'S-1-5-32-545'
if ($sid -in (Get-LocalGroupMember $admins).SID.Value) { throw 'Personal user must be a standard account.' }
if ($sid -notin (Get-LocalGroupMember $users).SID.Value) { Add-LocalGroupMember $users -Member $user }
$profileKey = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\$sid"
if (-not (Test-Path $profileKey)) {
    Add-Type -Name Profile -Namespace Landing -MemberDefinition @'
        [System.Runtime.InteropServices.DllImport("userenv.dll", CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int CreateProfile(string sid, string name, System.Text.StringBuilder path, uint size);
'@
    $path = New-Object Text.StringBuilder 260
    $hr = [Landing.Profile]::CreateProfile($sid,$UserName,$path,260)
    if ($hr -ne 0) { throw "Windows profile creation failed ($hr)." }
}
$profileDir = [Environment]::ExpandEnvironmentVariables((Get-ItemProperty $profileKey).ProfileImagePath)
if ($profileDir -ne (Join-Path "$env:SystemDrive\Users" $UserName)) { throw 'Unexpected profile directory.' }
function Set-Access([string]$Path,[string[]]$Options) {
    $null = & "$env:SystemRoot\System32\icacls.exe" $Path @Options
    if ($LASTEXITCODE) { throw "Could not set ACL on $Path." }
}
$null = [IO.Directory]::CreateDirectory($client)
if ((Get-Item $client).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected client directory.' }
$receipt = Join-Path $client 'user.sid'
$authFile = Join-Path $profileDir '.ssh\authorized_keys'
$line = 'no-port-forwarding,no-agent-forwarding,no-X11-forwarding '+$publicKey
if (Test-Path -LiteralPath $receipt) {
    if ((Get-Content $receipt -Raw).Trim() -ne $sid) { throw 'Unexpected client owner.' }
    if ((Get-Content -LiteralPath $authFile -Raw).Trim() -cne $line) { throw 'Personal SSH key differs from installed key.' }
} else {
    if (Test-Path -LiteralPath $authFile) { throw 'Refusing to replace an existing SSH identity.' }
    foreach ($dir in $profileDir,(Join-Path $profileDir '.ssh'),(Join-Path $profileDir '.claude')) {
        if (-not (Test-Path -LiteralPath $dir)) { $null = New-Item -ItemType Directory -Path $dir }
        if ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected reparse point.' }
    }
    foreach ($dir in (Join-Path $profileDir '.ssh'),(Join-Path $profileDir '.claude')) {
        Set-Access $dir @('/inheritance:r','/grant:r',("*${sid}:(OI)(CI)F"),'*S-1-5-18:(OI)(CI)F','*S-1-5-32-544:(OI)(CI)F')
    }
}
Set-Access $client @('/inheritance:r','/grant:r',("*${sid}:(OI)(CI)RX"),'*S-1-5-18:(OI)(CI)F','*S-1-5-32-544:(OI)(CI)F')
Set-Access $app @('/grant:r',("*${sid}:RX"))
$taskName = "ClaudeLanding-Verify-$sid"
$taskDescription = 'Check the existing protected CLI firewall rules, listener owner and selected exit on demand.'
$existingTask = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($existingTask -and $existingTask.Description -ne $taskDescription) { throw 'Unexpected existing task.' }
$engine = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$action = New-ScheduledTaskAction -Execute $engine -Argument ('-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "'+$runtime+'\bin\Check-Entry.ps1"') -WorkingDirectory "$env:SystemRoot\System32"
$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount
$options = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$null = Register-ScheduledTask -TaskName $taskName -Description $taskDescription -Action $action -Principal $principal -Settings $options -Force
$scheduler = New-Object -ComObject Schedule.Service
$scheduler.Connect()
$task = $scheduler.GetFolder('\').GetTask($taskName)
$task.SetSecurityDescriptor("D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;$sid)",0)
foreach ($file in 'Claude.cmd','Check-PersonalEntry.ps1') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination (Join-Path $client $file) -Force
}
Copy-Item -LiteralPath "$runtime\bin\LoginBrowser.exe" -Destination $client -Force
if (-not (Test-Path -LiteralPath $receipt)) {
    $stream = [IO.File]::Open($authFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        $bytes = [Text.Encoding]::ASCII.GetBytes($line+[Environment]::NewLine)
        $stream.Write($bytes,0,$bytes.Length)
    } finally { $stream.Dispose() }
    [IO.File]::WriteAllText($receipt,$sid,[Text.Encoding]::ASCII)
}
'Personal Windows identity provisioned.'

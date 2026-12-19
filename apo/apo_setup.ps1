param(
    [string]$Device = "",
    [switch]$Uninstall,
    [switch]$Update
)
$ErrorActionPreference = "Stop"

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) {
    $a = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"", "-Device", "`"$Device`"")
    if ($Uninstall) { $a += "-Uninstall" }
    if ($Update) { $a += "-Update" }
    $p = Start-Process powershell -Verb RunAs -ArgumentList $a -Wait -PassThru
    exit $p.ExitCode
}

$Clsid     = "{6E3B1C42-8F7A-4D2B-9C51-3A7E0F4D8B21}"
$InstDir   = Join-Path $env:ProgramFiles "SoundMixer"
$DllDst    = Join-Path $InstDir "SoundMixerAPO.dll"
$DllSrc    = Join-Path $PSScriptRoot "out\SoundMixerAPO.dll"
$DataDir   = Join-Path $env:ProgramData "SoundMixer"
$StateFile = Join-Path $DataDir "installed.json"
$CapBase   = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"
New-Item -ItemType Directory -Force $DataDir | Out-Null
Start-Transcript -Path (Join-Path $DataDir "setup.log") -Force | Out-Null
function Start-Audio {
    foreach ($n in "AudioEndpointBuilder", "audiosrv") {
        if ((Get-Service $n).Status -ne "Running") { Start-Service $n }
    }
}
trap {
    Write-Host "ОШИБКА: $_  (строка $($_.InvocationInfo.ScriptLineNumber))"
    try { Start-Audio } catch {}
    Stop-Transcript | Out-Null
    exit 1
}

$Props = [ordered]@{
    '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1'  = @('String', $Clsid)
    '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},5'  = @($null, $null)
    '{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},13' = @($null, $null)
    '{d3993a3f-99c2-4402-b5ec-a92a0367664b},5'  = @($null, $null)
    '{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5'  = @('DWord', 0)
}
$FxRel = "SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"

function Open-Fx([string]$id) {
    $rights = [System.Security.AccessControl.RegistryRights]"SetValue, ReadKey"
    $k = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("$FxRel\$id\FxProperties",
        [Microsoft.Win32.RegistryKeyPermissionCheck]::ReadWriteSubTree, $rights)
    if (-not $k) { throw "У микрофона $id нет ключа FxProperties" }
    return $k
}

function Find-Endpoints([string]$name) {
    foreach ($k in Get-ChildItem $CapBase) {
        if ((Get-ItemProperty $k.PSPath).DeviceState -ne 1) { continue }
        $p = Get-ItemProperty "$($k.PSPath)\Properties" -ErrorAction SilentlyContinue
        $full = "$($p.'{a45c254e-df1c-4efd-8020-67d146a850e0},2') ($($p.'{b3f8fa53-0004-438e-9003-51a46e139bfc},6'))"
        if ($k.PSChildName -eq $name -or $full.IndexOf($name, [StringComparison]::OrdinalIgnoreCase) -ge 0) { [pscustomobject]@{ Id = $k.PSChildName; Name = $full } }
    }
}

function Shm-Key([string]$id) { return ($id.Substring($id.LastIndexOf('.') + 1)).Trim('{', '}').ToLowerInvariant() }

if ($Uninstall) {
    if (-not (Test-Path $StateFile)) { Write-Host "SoundMixer APO не установлен."; Stop-Transcript | Out-Null; exit 0 }
    $state = Get-Content $StateFile -Raw | ConvertFrom-Json
    $all = @($state.endpoints)
    $remove = if ($Device) { @($all | Where-Object { $_.id -eq $Device -or (Shm-Key $_.id) -eq (Shm-Key $Device) }) } else { $all }
    if ($remove.Count -eq 0) { Write-Host "На этом микрофоне APO не установлен."; Stop-Transcript | Out-Null; exit 0 }
    $keep = @($all | Where-Object { $remove -notcontains $_ })
    Stop-Service AudioEndpointBuilder -Force
    foreach ($ep in $remove) {
        $k = Open-Fx $ep.id
        foreach ($o in $ep.original) {
            if ($o.exists) {
                $v = if ($o.kind -eq 'MultiString') { [string[]]@($o.value) } else { $o.value }
                $k.SetValue($o.name, $v, [Microsoft.Win32.RegistryValueKind]$o.kind)
            } else {
                $k.DeleteValue($o.name, $false)
            }
        }
        $k.Close()
        Remove-Item (Join-Path $DataDir "shm_$(Shm-Key $ep.id).bin") -ErrorAction SilentlyContinue
        Write-Host "Восстановлен: $($ep.name)"
    }
    if ($keep.Count -gt 0) {
        $state.endpoints = $keep
        $state | ConvertTo-Json -Depth 6 | Set-Content $StateFile -Encoding UTF8
        Start-Audio
        Write-Host "APO удалён с выбранного микрофона."
        Stop-Transcript | Out-Null
        exit 0
    }
    Remove-Item "HKLM:\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$Clsid" -Recurse -ErrorAction SilentlyContinue
    Remove-Item "HKLM:\SOFTWARE\Classes\CLSID\$Clsid" -Recurse -ErrorAction SilentlyContinue
    Start-Audio
    Remove-Item $DllDst -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $DataDir "shm*.bin") -ErrorAction SilentlyContinue
    Remove-Item $StateFile
    Write-Host "SoundMixer APO удалён, настройки микрофона восстановлены."
    Stop-Transcript | Out-Null
    exit 0
}

if (-not (Test-Path $DllSrc)) { throw "Нет $DllSrc. Сначала запустите build.bat" }
if ($Update) {
    if (-not (Test-Path $StateFile)) { Write-Host "APO не установлен, обновлять нечего."; Stop-Transcript | Out-Null; exit 0 }
    $ids = @((Get-Content $StateFile -Raw | ConvertFrom-Json).endpoints | ForEach-Object { $_.id })
    $eps = @(foreach ($id in $ids) { Find-Endpoints $id })
    if ($eps.Count -eq 0) { Write-Host "Микрофоны с APO сейчас не подключены."; Stop-Transcript | Out-Null; exit 0 }
} else {
    if (-not $Device) { throw "Не указан микрофон: -Device <имя или ID>" }
    $eps = @(Find-Endpoints $Device)
    if ($eps.Count -eq 0) { throw "Не найден активный микрофон, содержащий в имени '$Device'" }
}

New-Item -ItemType Directory -Force $InstDir | Out-Null
try {
    Copy-Item $DllSrc $DllDst -Force
} catch {
    try { Stop-Service audiosrv -Force; Copy-Item $DllSrc $DllDst -Force } finally { Start-Audio }
}

Remove-Item (Join-Path $DataDir "shm.bin") -ErrorAction SilentlyContinue
$ShmSize = 64 + 48000 * 4 * 2 * 4
foreach ($ep in $eps) {
    $Shm = Join-Path $DataDir "shm_$(Shm-Key $ep.Id).bin"
    if (-not (Test-Path $Shm) -or (Get-Item $Shm).Length -lt $ShmSize) {
        $fs = [IO.File]::Open($Shm, "OpenOrCreate", "ReadWrite", "ReadWrite"); $fs.SetLength($ShmSize); $fs.Close()
    }
    icacls $Shm /grant "*S-1-5-19:(M)" "*S-1-5-32-545:(M)" | Out-Null
}

$com = "HKLM:\SOFTWARE\Classes\CLSID\$Clsid"
New-Item -Force "$com\InprocServer32" | Out-Null
Set-ItemProperty $com "(default)" "SoundMixer APO"
Set-ItemProperty "$com\InprocServer32" "(default)" $DllDst
Set-ItemProperty "$com\InprocServer32" "ThreadingModel" "Both"

$reg = "HKLM:\SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$Clsid"
New-Item -Force $reg | Out-Null
$vals = @{ FriendlyName = "SoundMixer APO"; Copyright = "Copyright (C) 2026 valkdz";
           APOInterface0 = "{FD7F2B29-24D0-4b5c-B177-592C39F9CA10}" }
foreach ($n in $vals.Keys) { New-ItemProperty $reg $n -Value $vals[$n] -PropertyType String -Force | Out-Null }
$dw = @{ MajorVersion = 1; MinorVersion = 0; Flags = 0x0E; MinInputConnections = 1; MaxInputConnections = 1;
         MinOutputConnections = 1; MaxOutputConnections = 1; MaxInstances = 0xFFFFFFFF; NumAPOInterfaces = 1 }
foreach ($n in $dw.Keys) { New-ItemProperty $reg $n -Value ([int]$dw[$n]) -PropertyType DWord -Force | Out-Null }

Stop-Service AudioEndpointBuilder -Force
$state = @{ endpoints = @() }
if (Test-Path $StateFile) { $state.endpoints = @((Get-Content $StateFile -Raw | ConvertFrom-Json).endpoints) }
foreach ($ep in $eps) {
    Write-Host "Микрофон: $($ep.Name)  $($ep.Id)"
    $k = Open-Fx $ep.Id
    $entry = $state.endpoints | Where-Object { $_.id -eq $ep.Id } | Select-Object -First 1
    if (-not $entry) {
        $entry = [pscustomobject]@{ id = $ep.Id; name = $ep.Name; original = @() }
        $state.endpoints += $entry
    }
    $names = $k.GetValueNames()
    foreach ($n in $Props.Keys) {
        if (@($entry.original | Where-Object { $_.name -eq $n }).Count) { continue }
        if ($names -contains $n) {
            $o = [pscustomobject]@{ name = $n; exists = $true; kind = $k.GetValueKind($n).ToString(); value = $k.GetValue($n) }
        } else {
            $o = [pscustomobject]@{ name = $n; exists = $false; kind = $null; value = $null }
        }
        $entry.original = @($entry.original) + $o
    }
    $state | ConvertTo-Json -Depth 6 | Set-Content $StateFile -Encoding UTF8
    foreach ($n in $Props.Keys) {
        if ($null -eq $Props[$n][0]) { $k.DeleteValue($n, $false) }
        else { $k.SetValue($n, $Props[$n][1], [Microsoft.Win32.RegistryValueKind]$Props[$n][0]) }
    }
    $k.Close()
}
Start-Audio
Write-Host "Готово: SoundMixer APO установлен. Для удаления: apo_setup.ps1 -Uninstall"
Stop-Transcript | Out-Null

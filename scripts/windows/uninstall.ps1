#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
Desinstala los servicios y la app de Atalaya. Conserva la configuración y los datos, salvo que se use -DeleteData.

.PARAMETER DeleteData
Borra también la configuración, el historial y los registros. No se puede deshacer.
#>
[CmdletBinding()]
param([switch]$DeleteData)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$programs = Join-Path $env:ProgramFiles 'Atalaya'
$dataRoot = Join-Path $env:ProgramData 'Atalaya'
$reader = 'AtalayaSmartReader'
$names = 'AtalayaCollector', $reader, 'AtalayaBmc', 'AtalayaUplink'

function Get-MemberSid($Group) {
    # IsMember no reconoce las cuentas de servicio por su SID, así que se leen los SID de todos los miembros.
    @($Group.Invoke('Members') | ForEach-Object {
        (New-Object Security.Principal.SecurityIdentifier(([ADSI]$_).InvokeGet('objectSid'), 0)).Value
    })
}

foreach ($name in $names) {
    if (Get-Service -Name $name -ErrorAction SilentlyContinue) { Stop-Service -Name $name -Force }
}

# Tarea de las pruebas activas. Si hay un autotest en marcha, el disco lo termina por su cuenta: solo lee.
if (Get-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -ErrorAction SilentlyContinue) {
    Stop-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas'
    Unregister-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -Confirm:$false
}
try {
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $scheduler.GetFolder('\').DeleteFolder('Atalaya', 0)
}
catch {
    # La carpeta no existe o tiene otras tareas: se deja.
}

# Solo se cierra la app instalada, no otras copias.
$appPath = Join-Path (Join-Path $programs 'App') 'Atalaya.App.exe'
Get-Process -Name 'Atalaya.App' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $appPath } |
    ForEach-Object { Stop-Process -Id $_.Id -Force -Confirm:$false; $_.WaitForExit(10000) | Out-Null }
foreach ($folder in 'CommonPrograms', 'CommonStartup') {
    $shortcut = Join-Path ([Environment]::GetFolderPath($folder)) 'Atalaya.lnk'
    if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut -Force -Confirm:$false }
}

# El lector se quita de Administradores antes de borrar el servicio, mientras Windows aún reconoce su cuenta.
if (Get-Service -Name $reader -ErrorAction SilentlyContinue) {
    $sid = (New-Object Security.Principal.NTAccount("NT SERVICE\$reader")).Translate([Security.Principal.SecurityIdentifier])
    $groupName = (New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
    $group = [ADSI]"WinNT://$env:COMPUTERNAME/$groupName,group"
    if ((Get-MemberSid $group) -contains $sid.Value) {
        $group.Remove("WinNT://$($sid.Value)")
        if ((Get-MemberSid $group) -contains $sid.Value) {
            throw "No se pudo quitar $reader del grupo $groupName. Los servicios están detenidos, pero no se han borrado."
        }
    }
}

foreach ($name in $names) {
    if (Get-Service -Name $name -ErrorAction SilentlyContinue) {
        sc.exe delete $name | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "No se pudo borrar el servicio $name (código $LASTEXITCODE)." }
    }
}

foreach ($eventSource in 'Atalaya.Collector', 'Atalaya.SmartReader') {
    if ([Diagnostics.EventLog]::SourceExists($eventSource)) { Remove-EventLog -Source $eventSource }
}

if (Test-Path -LiteralPath $programs) { Remove-Item -LiteralPath $programs -Recurse -Force -Confirm:$false }

if (-not (Test-Path -LiteralPath $dataRoot)) {
    Write-Output 'Atalaya se ha desinstalado.'
}
elseif ($DeleteData) {
    # No se borra el contenido de otra carpeta a través de un enlace.
    if ((Get-Item -LiteralPath $dataRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "$dataRoot es un enlace. No se han borrado los datos."
    }
    Remove-Item -LiteralPath $dataRoot -Recurse -Force -Confirm:$false
    Write-Output 'Atalaya y sus datos se han eliminado.'
}
else {
    Write-Output "Atalaya se ha desinstalado. Los datos se conservan en $dataRoot"
}

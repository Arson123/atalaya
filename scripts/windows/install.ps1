#Requires -Version 5.1
#Requires -RunAsAdministrator
<#
.SYNOPSIS
Instala o actualiza los servicios y la app de Atalaya. Conserva la configuración y los datos existentes.

.PARAMETER Source
Carpeta que contiene las subcarpetas Collector, SmartReader y App ya publicadas. Si no se indica, usa la carpeta publish del proyecto.
#>
[CmdletBinding()]
param([string]$Source)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# Con -File, Windows PowerShell 5.1 aún no conoce $PSScriptRoot en los valores predeterminados de param.
if (-not $Source) { $Source = Join-Path $PSScriptRoot '..\..\publish' }

$programs = Join-Path $env:ProgramFiles 'Atalaya'
$dataRoot = Join-Path $env:ProgramData 'Atalaya'
$collector = 'AtalayaCollector'
$reader = 'AtalayaSmartReader'
$bmc = 'AtalayaBmc'
$uplink = 'AtalayaUplink'
$services = @(
    @{ Name = $collector; Folder = 'Collector'; Exe = 'Atalaya.Collector.exe'; Display = 'Atalaya'
       Description = 'Vigila la salud del hardware en modo de solo lectura.' }
    @{ Name = $reader; Folder = 'SmartReader'; Exe = 'Atalaya.SmartReader.exe'; Display = 'Atalaya - Lector SMART'
       Description = 'Lee los datos SMART con smartctl. No recibe órdenes ni usa la red.' }
    # Sin BMC configurado no se conecta a nada.
    @{ Name = $bmc; Folder = 'Collector'; Exe = 'Atalaya.Collector.exe'; Arguments = ' --bmc'; Display = 'Atalaya - BMC'
       Description = 'Lee el BMC del servidor por Redfish, si se configura.' }
    # Sin consola configurada no se conecta a nada.
    @{ Name = $uplink; Folder = 'Collector'; Exe = 'Atalaya.Collector.exe'; Arguments = ' --uplink'; Display = 'Atalaya - Consola central'
       Description = 'Envía el estado a la consola central, si se configura. Nunca recibe órdenes.' }
)

# SID, para que funcione con Windows en cualquier idioma.
$administrators = '*S-1-5-32-544'
$system = '*S-1-5-18'

$app = @{ Folder = 'App'; Exe = 'Atalaya.App.exe' }
$appPath = Join-Path (Join-Path $programs $app.Folder) $app.Exe
$shortcuts = @(
    @{ Path = Join-Path ([Environment]::GetFolderPath('CommonPrograms')) 'Atalaya.lnk'; Arguments = '' }
    # Se abre en la bandeja al iniciar sesión, para recibir los avisos.
    @{ Path = Join-Path ([Environment]::GetFolderPath('CommonStartup')) 'Atalaya.lnk'; Arguments = '--tray' }
)

function Invoke-Native([string]$Program, [string[]]$Arguments) {
    $output = & $Program @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Program $($Arguments -join ' ') falló con el código ${LASTEXITCODE}: $($output -join ' ')"
    }
}

function Set-FolderPermission([string]$Path, [string[]]$Grants) {
    # Quita los permisos heredados para que solo se apliquen los indicados.
    Invoke-Native 'icacls.exe' (@($Path, '/inheritance:r', '/grant:r') + $Grants)
}

function Assert-SafeFolder([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) { return }

    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "$Path no es una carpeta normal. Revísala antes de instalar."
    }

    # Cualquier usuario puede crear carpetas en ProgramData: no se usa una preparada por otra cuenta. Su propietario
    # podría recuperar el control aunque se cambien los permisos.
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([Security.Principal.SecurityIdentifier]).Value
    if ($owner -notin 'S-1-5-32-544', 'S-1-5-18') {
        throw "$Path no pertenece a Administradores ni a SYSTEM. Revísala antes de instalar."
    }
}

function Get-MemberSid($Group) {
    # IsMember no reconoce las cuentas de servicio por su SID, así que se leen los SID de todos los miembros.
    @($Group.Invoke('Members') | ForEach-Object {
        (New-Object Security.Principal.SecurityIdentifier(([ADSI]$_).InvokeGet('objectSid'), 0)).Value
    })
}

function Undo-Update {
    Write-Warning 'La instalación falló. Se recuperan los programas y servicios anteriores.'
    foreach ($service in $services) {
        if (Get-Service -Name $service.Name -ErrorAction SilentlyContinue) {
            Stop-Service -Name $service.Name -Force
        }
    }

    if (Test-Path -LiteralPath $backup) {
        if (Test-Path -LiteralPath $programs) { Remove-Item -LiteralPath $programs -Recurse -Force -Confirm:$false }
        Move-Item -LiteralPath $backup -Destination $programs
    }
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -Confirm:$false }

    # Los servicios y la tarea creados en esta instalación usarían un programa anterior que no los conoce.
    foreach ($service in $services) {
        if ($service.Name -notin $existed -and (Get-Service -Name $service.Name -ErrorAction SilentlyContinue)) {
            Invoke-Native 'sc.exe' @('delete', $service.Name)
        }
    }
    if (-not $taskExisted -and (Get-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -ErrorAction SilentlyContinue)) {
        Unregister-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -Confirm:$false
    }

    # La versión anterior podría no incluir la app.
    if (-not (Test-Path -LiteralPath $appPath)) {
        foreach ($item in $shortcuts) {
            if (Test-Path -LiteralPath $item.Path) { Remove-Item -LiteralPath $item.Path -Force -Confirm:$false }
        }
    }
    foreach ($name in $wasRunning) { Start-Service -Name $name }
}

# 1. Comprobaciones previas: todavía no se cambia nada.
$Source = (Resolve-Path -LiteralPath $Source).Path
foreach ($program in $services + $app) {
    $exe = Join-Path (Join-Path $Source $program.Folder) $program.Exe
    if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Falta $exe. Publica el proyecto antes de instalarlo." }
}
$defaultConfig = Join-Path $PSScriptRoot '..\..\config\atalaya.json'
if (-not (Test-Path -LiteralPath $defaultConfig -PathType Leaf)) { throw "Falta $defaultConfig." }
$folders = @{}
foreach ($name in 'config', 'data', 'smart', 'bmc', 'secrets', 'metrics') { $folders[$name] = Join-Path $dataRoot $name }
Assert-SafeFolder $dataRoot
foreach ($folder in $folders.Values) { Assert-SafeFolder $folder }

$staging = "$programs.new"
$backup = "$programs.old"
foreach ($path in $staging, $backup) {
    if (Test-Path -LiteralPath $path) { throw "Existe $path, de una instalación interrumpida. Revísala antes de continuar." }
}
if (-not (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'smartmontools\bin\smartctl.exe'))) {
    Write-Warning 'No se encontró smartctl. Sin él, los discos saldrán en Unknown.'
}

# 2. Programas: la copia se completa antes de reemplazar la versión anterior.
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    # Varios servicios comparten la carpeta Collector: cada carpeta se copia una sola vez.
    foreach ($folder in @($services + $app | ForEach-Object { $_.Folder } | Select-Object -Unique)) {
        Copy-Item -LiteralPath (Join-Path $Source $folder) -Destination $staging -Recurse
    }
}
catch {
    Remove-Item -LiteralPath $staging -Recurse -Force -Confirm:$false
    throw
}

# Si falla cualquier paso a partir de aquí, se recuperan los programas y servicios anteriores.
$wasRunning = @($services | ForEach-Object { Get-Service -Name $_.Name -ErrorAction SilentlyContinue } |
    Where-Object { $_.Status -eq 'Running' } | ForEach-Object { $_.Name })
$existed = @($services | ForEach-Object { Get-Service -Name $_.Name -ErrorAction SilentlyContinue } | ForEach-Object { $_.Name })
$taskExisted = [bool](Get-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -ErrorAction SilentlyContinue)
try {
foreach ($service in $services) {
    if (Get-Service -Name $service.Name -ErrorAction SilentlyContinue) {
        Stop-Service -Name $service.Name -Force
    }
}

# Solo se cierra la app instalada, no otras copias.
Get-Process -Name 'Atalaya.App' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $appPath } |
    ForEach-Object { Stop-Process -Id $_.Id -Force -Confirm:$false; $_.WaitForExit(10000) | Out-Null }

if (Test-Path -LiteralPath $programs) { Move-Item -LiteralPath $programs -Destination $backup }
Move-Item -LiteralPath $staging -Destination $programs

# 3. Servicios: cada uno usa su propia cuenta virtual, sin contraseña.
foreach ($service in $services) {
    $exe = Join-Path (Join-Path $programs $service.Folder) $service.Exe
    if (-not (Get-Service -Name $service.Name -ErrorAction SilentlyContinue)) {
        # Las comillas evitan que Windows ejecute otro programa si la ruta tiene espacios.
        $arguments = if ($service.ContainsKey('Arguments')) { $service.Arguments } else { '' }
        New-Service -Name $service.Name -BinaryPathName "`"$exe`"$arguments" -DisplayName $service.Display `
            -Description $service.Description -StartupType Automatic | Out-Null
    }

    Invoke-Native 'sc.exe' @('config', $service.Name, 'obj=', "NT SERVICE\$($service.Name)")
    # Único privilegio: recorrer carpetas. El acceso del lector a los discos depende de su grupo.
    Invoke-Native 'sc.exe' @('privs', $service.Name, 'SeChangeNotifyPrivilege')
    Invoke-Native 'sc.exe' @('failure', $service.Name, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000')
    # También se reinicia si termina con un código de error.
    Invoke-Native 'sc.exe' @('failureflag', $service.Name, '1')

    $eventSource = [IO.Path]::GetFileNameWithoutExtension($service.Exe)
    if (-not [Diagnostics.EventLog]::SourceExists($eventSource)) {
        New-EventLog -LogName Application -Source $eventSource
    }
}

# 4. Solo el lector SMART pertenece a Administradores.
$readerSid = (New-Object Security.Principal.NTAccount("NT SERVICE\$reader")).Translate([Security.Principal.SecurityIdentifier])
$groupName = (New-Object Security.Principal.SecurityIdentifier('S-1-5-32-544')).Translate([Security.Principal.NTAccount]).Value.Split('\')[-1]
$group = [ADSI]"WinNT://$env:COMPUTERNAME/$groupName,group"
if ((Get-MemberSid $group) -notcontains $readerSid.Value) {
    $group.Add("WinNT://$($readerSid.Value)")
    if ((Get-MemberSid $group) -notcontains $readerSid.Value) {
        throw "No se pudo añadir $reader al grupo $groupName."
    }
}

# 5. Datos: cada servicio solo puede escribir en su carpeta.
$collectorAccount = "NT SERVICE\$collector"
$readerAccount = "NT SERVICE\$reader"
$bmcAccount = "NT SERVICE\$bmc"
$uplinkAccount = "NT SERVICE\$uplink"
$full = @("${administrators}:(OI)(CI)F", "${system}:(OI)(CI)F")
if (-not (Test-Path -LiteralPath $dataRoot)) { New-Item -ItemType Directory -Path $dataRoot | Out-Null }
# Se comprueba otra vez: otra cuenta podría haber creado la carpeta después de la primera comprobación.
Assert-SafeFolder $dataRoot
Set-FolderPermission $dataRoot ($full + "${collectorAccount}:RX" + "${readerAccount}:RX" + "${bmcAccount}:RX" + "${uplinkAccount}:RX")
# Desde aquí, otras cuentas ya no pueden crear nada dentro, pero podrían haberlo hecho antes.
foreach ($folder in $folders.Values) {
    if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null }
    Assert-SafeFolder $folder
}
Set-FolderPermission $folders['config'] ($full + "${collectorAccount}:(OI)(CI)RX" + "${readerAccount}:(OI)(CI)RX" + "${bmcAccount}:(OI)(CI)RX" + "${uplinkAccount}:(OI)(CI)RX")
# Solo el servicio del BMC escribe su informe y solo él puede leer la credencial cifrada.
Set-FolderPermission $folders['bmc'] ($full + "${bmcAccount}:(OI)(CI)M" + "${collectorAccount}:(OI)(CI)RX")
Set-FolderPermission $folders['secrets'] ($full + "${bmcAccount}:(OI)(CI)R" + "${uplinkAccount}:(OI)(CI)R")
# Métricas para windows_exporter, que se ejecuta como SYSTEM: solo las escribe el servicio principal.
Set-FolderPermission $folders['metrics'] ($full + "${collectorAccount}:(OI)(CI)M")
Set-FolderPermission $folders['data'] ($full + "${collectorAccount}:(OI)(CI)M")
Set-FolderPermission $folders['smart'] ($full + "${readerAccount}:(OI)(CI)M" + "${collectorAccount}:(OI)(CI)RX")

$config = Join-Path $folders['config'] 'atalaya.json'
if (Test-Path -LiteralPath $config) {
    Write-Output "Se conserva la configuración: $config"
}
else {
    Copy-Item -LiteralPath $defaultConfig -Destination $config
}

# 6. Inicio: se comprueba que los servicios sigan activos, no solo que hayan arrancado.
# El del BMC y el de la consola se inician aunque no estén configurados: sin configuración no se conectan a nada.
$names = @($services | ForEach-Object { $_.Name })
foreach ($name in $names) { Start-Service -Name $name }
Start-Sleep -Seconds 15
$stopped = @(Get-Service -Name $names | Where-Object { $_.Status -ne 'Running' })
if ($stopped.Count -gt 0) {
    throw "No siguen activos: $($stopped.Name -join ', '). Revisa el registro Aplicación de Windows."
}

# 7. Pruebas activas: cada hora, como SYSTEM, comprueba si toca un autotest SMART. Sin activeTests.enabled no hace nada.
$hourly = New-ScheduledTaskTrigger -Daily -At '00:00'
$hourly.Repetition = (New-ScheduledTaskTrigger -Once -At '00:00' -RepetitionInterval (New-TimeSpan -Hours 1) `
    -RepetitionDuration (New-TimeSpan -Days 1)).Repetition
# El propio programa decide si hay corriente y detiene el autotest al acabar la ventana de mantenimiento.
$taskSettings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew `
    -ExecutionTimeLimit (New-TimeSpan -Hours 24)
Register-ScheduledTask -TaskPath '\Atalaya\' -TaskName 'PruebasActivas' -Force -Trigger $hourly -Settings $taskSettings `
    -Description 'Atalaya: autotests SMART programados, solo si están activados en la configuración.' `
    -Action (New-ScheduledTaskAction -Execute (Join-Path (Join-Path $programs 'Collector') 'Atalaya.Collector.exe') -Argument '--run-scheduled-tests') `
    -Principal (New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest) | Out-Null

# 8. Accesos directos. La app no se abre desde aquí porque se ejecutaría como administrador.
$shell = New-Object -ComObject WScript.Shell
foreach ($item in $shortcuts) {
    $shortcut = $shell.CreateShortcut($item.Path)
    $shortcut.TargetPath = $appPath
    $shortcut.Arguments = $item.Arguments
    $shortcut.WorkingDirectory = Split-Path -Parent $appPath
    $shortcut.Description = 'Estado del hardware'
    $shortcut.Save()
}
}
catch {
    $failure = $_
    try { Undo-Update }
    catch { Write-Warning "No se pudo recuperar todo: $($_.Exception.Message) Revisa $programs, $backup y los servicios." }
    throw $failure
}

# Queda fuera del bloque anterior: una copia borrada a medias ya no sirve para recuperar la versión anterior.
if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup -Recurse -Force -Confirm:$false }
Write-Output 'Atalaya está instalado y sus servicios están activos. Abre la app desde el menú Inicio.'

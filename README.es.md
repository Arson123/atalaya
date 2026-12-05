<p align="center"><img src="assets/atalaya.svg" width="96" height="96" alt=""></p>

# Atalaya

[English](README.md) · **Español**

[![Pruebas en Linux](https://github.com/Arson123/atalaya/actions/workflows/linux.yml/badge.svg)](https://github.com/Arson123/atalaya/actions/workflows/linux.yml)
[![Versión](https://img.shields.io/github/v/release/Arson123/atalaya?include_prereleases&label=versi%C3%B3n)](https://github.com/Arson123/atalaya/releases)
[![Licencia MIT](https://img.shields.io/badge/licencia-MIT-blue.svg)](LICENSE)

Atalaya vigila la salud del hardware de un computador de forma continua y en solo lectura. Explica cada alerta y **nunca da por sano un dato que no pudo leer**.

> **⚠️ En pruebas.** La primera versión para Windows 11 funciona, pero solo se ha instalado y probado en **un PC**. Sus archivos **no están firmados**, así que Windows mostrará un aviso de SmartScreen, y Smart App Control u otra directiva de seguridad puede bloquearlos. **¿Tienes un NVMe, un HDD, un portátil o Linux?** [Ayúdanos a probarlo](https://github.com/Arson123/atalaya/issues).

<p align="center"><img src="assets/screenshot.png" width="720" alt="Ventana de Atalaya en Windows 11: la cabecera dice Revisa la RAM por 5 pantallazos recientes; los discos, la CPU, la GPU y la red están bien."></p>

## Inicio rápido (Windows 11 x64)

1. Instala smartmontools: `winget install --id smartmontools.smartmontools --exact`
2. Descarga `atalaya-<versión>-win-x64.zip` y `SHA256SUMS.txt` de [Versiones](https://github.com/Arson123/atalaya/releases) y [comprueba la descarga](#comprobar-la-descarga).
3. Descomprímelo, revisa [`install.ps1`](scripts/windows/install.ps1) y ejecútalo desde esa carpeta en PowerShell **como administrador**:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\install.ps1
   ```

4. Abre **Atalaya** desde el menú Inicio, sin permisos de administrador.

Antes de instalar, lee [qué cambia la instalación](#qué-cambia-la-instalación).

## Contenido

- [Estado del proyecto](#estado-del-proyecto)
- [Qué vigila](#qué-vigila)
- [Estados y cobertura](#estados-y-cobertura)
- [Cómo se evalúa la RAM](#cómo-se-evalúa-la-ram)
- [Arquitectura](#arquitectura)
- [Compilar y probar](#compilar-y-probar)
- [Instalar, actualizar y desinstalar](#instalar-actualizar-y-desinstalar)
- [Uso](#uso)
- [Configuración](#configuración)
- [Linux (en desarrollo)](#linux-en-desarrollo)
- [Seguridad y privacidad](#seguridad-y-privacidad)
- [Limitaciones](#limitaciones)
- [Solución de problemas](#solución-de-problemas)
- [Próximas etapas](#próximas-etapas)
- [Contribuir](#contribuir)
- [Licencia](#licencia)

## Estado del proyecto

Un sistema solo aparecerá como soportado **después de probar Atalaya en un equipo real**.

| Plataforma | Estado |
|---|---|
| Windows 11 x64 | En pruebas, en un solo PC |
| Linux | **En desarrollo:** el servicio se puede [instalar desde el código](#instalar-en-linux) y se ha probado en máquinas virtuales de GitHub. Los lectores también se probaron en [un PC real sin instalar Linux](#prueba-en-un-pc-real). La app de Linux solo se ha probado sin escritorio real |
| macOS | Pendiente; la telemetría será más limitada |
| Servidores con BMC | **En desarrollo:** probado con datos de ejemplo y con el simulador de DMTF |
| Máquinas virtuales | Sin vigilancia del hardware; salen en Unknown. Falta probarlo en una máquina virtual real |

**Probado en un PC real con Windows 11:**

- Lectura de dos SSD SATA, RAM sin ECC, CPU, una GPU NVIDIA sin ECC y una conexión Ethernet
- Instalación con el comando de este README, actualización y desinstalación, tanto conservando los datos como borrándolos con `-DeleteData`
- Permisos de los servicios, reinicio tras cerrarlos a la fuerza y lectura como usuario normal
- Ventana, avisos, inicio en la bandeja al iniciar sesión y una sola instancia de la app
- Un autotest SMART corto real, lanzado por la tarea programada, en los dos SSD

**Falta por probar:**

- **Hardware:** NVMe, HDD, batería, RAM ECC, GPU con ECC, discos RAID o USB, y discos retirados o conectados en otro orden
- **Uso:** un lector de pantalla real
- **Seguridad:** acceso por red o desde otra cuenta, y una prueba de penetración independiente
- **Consumo:** medición durante 168 horas activas (en curso)
- **Instalación:** un fallo real durante la actualización (la recuperación solo se ha simulado)

## Qué vigila

Esto es lo que incluye la primera versión para Windows:

| Componente | Datos principales |
|---|---|
| Discos ATA y NVMe | Errores, desgaste, reserva, temperatura y resultados de autotests |
| CPU | Errores de hardware registrados por Windows (WHEA) y límites de velocidad impuestos por el firmware (evento 37) |
| RAM | Módulos, ECC si está disponible, pantallazos azules y resultados del diagnóstico de memoria de Windows |
| GPU NVIDIA | Temperatura, potencia, errores ECC, reasignaciones de memoria (incluidas las pendientes y fallidas) y motivos de reducción de velocidad |
| Batería | Capacidad actual frente a la de diseño y ciclos |
| Red | Enlace, velocidad, dúplex y errores |
| Sensores de la placa | Sin lector en esta versión; salen en Unknown |

No instala drivers. Las **pruebas activas** (autotests SMART) están desactivadas por defecto: ver «Pruebas activas».

## Estados y cobertura

| Código | Estado | En la app | Significado |
|---:|---|---|---|
| 0 | **OK** | Bien | Los datos que determinan el estado se leyeron y están dentro de los límites |
| 1 | **Warning** | Atención | Hay una señal que conviene revisar |
| 2 | **Critical** | Grave | Hay una señal grave que requiere atención |
| 3 | **Unknown** | Sin datos | No hay datos suficientes o fiables para evaluar el estado |

La app y sus avisos usan las palabras claras; el README, los registros y las métricas de Prometheus, los nombres técnicos. En la app, un componente que solo tiene datos que Atalaya no puede leer sale como **Sin vigilancia**.

Para calcular el estado de cada componente y del equipo, el orden es **Critical > Warning > Unknown > OK**. Los códigos no indican esa prioridad. Cada Warning o Critical muestra la métrica, el valor, el umbral y la fuente.

La **cobertura** indica cuántos datos se leyeron de todos los esperados. Siempre aparece junto al estado.

### Cuándo un Unknown no cambia el estado general

Hay dos excepciones. Ambas son visibles y bajan la cobertura:

1. **Dato no soportado:** se confirmó que el hardware o el sistema no lo ofrece, como los avisos de errores en tiempo real en una RAM sin ECC.
2. **Sin lector:** Atalaya todavía no puede leer ese dato, como los ventiladores en Windows.

Los errores de lectura, la falta de permisos, los tiempos agotados y la falta de `smartctl` **sí pueden cambiar el estado**. Ni un componente ni el equipo salen en OK sin datos válidos. Estas excepciones no se aplican a las máquinas virtuales.

### RAID y redundancia

Atalaya lee los RAID por software de Linux (`mdadm`, en `/sys/block/md*/md`) y los espacios de almacenamiento de Windows (`MSFT_VirtualDisk` y `MSFT_VirtualDiskToPhysicalDisk`). Cada volumen aparece en Discos como `raid.volume`, con los discos que puede perder sin perder datos.

| Situación | Volumen |
|---|---|
| Inactivo o roto | **Critical** |
| Discos en Critical, y entre ellos y los que no se pueden leer superan los que el volumen puede perder | **Critical** |
| Le falta algún disco, tiene discos en Critical sin superar ese límite o alguno está en Warning | **Warning** |
| No se puede leer su estado o el de algún disco | **Unknown** |

Un disco en Critical **sigue mostrando Critical y su aviso se envía igual**. Pero si todos sus volúmenes siguen protegidos, cuenta como Warning en el resumen de Discos y del equipo, al estilo de HealthRollup de Redfish (RG-04). Por ejemplo, en un RAID 1 sano, un disco en Critical deja el equipo en Warning.

- **Redundancia:** RAID 1, el número de discos menos 1; RAID 4 y 5, 1; RAID 6, 2; RAID 10, 1, el caso más desfavorable. En Windows, la que indica el espacio (`PhysicalDiskRedundancy`), solo si está sano: Windows no dice cuántos discos faltan.
- **No se leen** el RAID por hardware ni los espejos de discos dinámicos de Windows.
- **Pruebas:** solo con datos simulados. Falta probarlo con un RAID real.

### Discos en reposo

Atalaya evita despertar los discos en reposo, aunque falta comprobarlo con un HDD. Conserva su última lectura hasta 24 horas, con la fecha original, y solo la usa si puede identificar el disco con seguridad. Si no hay una lectura reciente, el disco sale en Unknown hasta que se active.

### Fuentes principales y alternativas

Una fuente **alternativa** puede sustituir a la principal. Una **complementaria** solo añade información. Si un dato no se puede leer y no tiene una alternativa válida, sale en Unknown, salvo que se confirme que el equipo no tiene ese componente.

| Dato | Fuente principal | Alternativa o complemento | Si no hay un dato válido |
|---|---|---|---|
| SMART | `smartctl` | **Complemento:** el estado de `MSFT_PhysicalDisk`. Puede avisar de un problema, pero no sustituye los datos SMART | Unknown, aunque Windows considere sano el disco |
| Disco en reposo | `smartctl` | **Alternativa:** la última lectura, hasta 24 horas, si se identifica el disco con seguridad | Unknown |
| Identificación de discos | Modelo y número de serie | **Alternativa:** si la serie tiene otro formato, el modelo. Cada lectura cuenta para un solo disco y no se conserva si entra en reposo | Unknown |
| ECC de la RAM | Tipo de corrección de SMBIOS | **Alternativa:** comparar el ancho total y el de datos de todos los módulos | Unknown |
| Eventos de Windows | Registro System | **Complemento:** la suscripción avisa al momento. El historial conserva los eventos si se borra el registro, pero no lo sustituye si no se puede leer | Unknown |
| Reducción de velocidad de la GPU | `nvmlDeviceGetCurrentClocksEventReasons` | **Alternativa:** su nombre anterior, `nvmlDeviceGetCurrentClocksThrottleReasons` | Unknown |
| Batería | Clases de `root\WMI` | **Complemento:** `GetSystemPowerStatus` solo confirma si hay batería. Si la batería no tiene un ID propio, se usa el de su puerto | Unknown si hay batería o no se puede comprobar |
| Red | `MSFT_NetAdapter` y sus estadísticas | Ninguna | Unknown |

## Cómo se evalúa la RAM

La RAM sin ECC no avisa al sistema de sus errores en tiempo real. Para evaluar también estos equipos, Atalaya combina los datos de los módulos, las señales de Windows y el resultado de su diagnóstico de memoria.

| Estado | Condición |
|---|---|
| **Critical** | El último diagnóstico que dio un resultado encontró errores |
| **Warning** | Falta memoria, hay 2 o más pantallazos en 90 días sin una prueba limpia posterior al último, o hay una ráfaga de errores corregidos (WHEA 47) |
| **OK** | Hay una prueba limpia de los últimos 90 días y ninguna otra señal de problema |
| **Unknown** | No hay ninguna prueba o la última prueba limpia ya venció |

Windows indica que el procesador informa los errores graves WHEA 18, por lo que aparecen en la **CPU** como Critical. Como la causa puede ser otra, el aviso también recomienda probar la RAM.

Los plazos y límites se pueden configurar.

- Un pantallazo azul **no demuestra** que falle la RAM; también puede causarlo un controlador.
- Una prueba limpia **no garantiza** que la RAM esté sana. La app muestra cuántos días han pasado desde la última prueba con resultado.
- El *on-die ECC* de DDR5 no equivale a una memoria ECC completa.
- Atalaya puede recomendar el diagnóstico de memoria de Windows (`mdsched.exe`), pero **no lo inicia**. Esa prueba reinicia el equipo, así que guarda tu trabajo antes de usarla.

## Arquitectura

```text
Lector SMART (cuenta dedicada, en el grupo Administradores)
  |-- solo ejecuta smartctl con comandos fijos
  |-- sin red y sin recibir órdenes
  |
  | resultado en una carpeta protegida
  v
Servicio Atalaya (cuenta dedicada, fuera del grupo Administradores)
  |-- eventos de Windows
  |-- un proceso aislado por lectura
  |-- reglas, historial SQLite, alertas y log JSON
  |
  | canal local de solo lectura
  v
App Avalonia (sin administrador): ventana e icono en la bandeja
```

- Si un lector se bloquea o falla, los demás siguen funcionando. Si Windows no puede cerrarlo, Atalaya no abre otro igual hasta que termine, salvo que se reinicie el servicio.
- Si otro programa ocupa el nombre del canal local, la app muestra Unknown, pero la vigilancia continúa.
- Si el servicio no responde o los datos son antiguos, la app muestra Unknown, nunca el último OK.
- Cada informe SMART cuenta una sola vez: repetirlo no equivale a otra lectura ni puede cerrar una alerta.
- Las reglas de red, batería, GPU y discos, el historial y las alertas son comunes. Las de RAM, CPU y sensores están separadas para Windows y Linux. Sus lectores empiezan a la vez que los comunes.

Tecnologías: C#, .NET 10 LTS, Avalonia 12 y SQLite. Los datos SMART se leen con [smartmontools](https://www.smartmontools.org/), que se instala aparte y no se distribuye con Atalaya.

## Compilar y probar

Estos pasos compilan el código y ejecutan las pruebas. **No instalan Atalaya.**

Necesitas:

- Windows 11 x64
- [Git](https://git-scm.com/)
- [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0)

1. Clona el repositorio:

   ```powershell
   git clone https://github.com/Arson123/atalaya.git Atalaya
   cd Atalaya
   ```

2. Compila el código y ejecuta las pruebas:

   ```powershell
   dotnet build -c Release
   dotnet test -c Release
   ```

En Windows se omiten las pruebas que solo funcionan en Linux.

En Linux se pueden compilar y probar la base común, los lectores y el servicio de Linux. Necesitas Git y el SDK de .NET 10. Clona el repositorio y ejecuta este comando desde su carpeta, **sin usar `root`**:

```bash
dotnet test tests/Atalaya.Core.Tests -c Release
```

En cada subida y cada *pull request*, GitHub ejecuta estas pruebas en Ubuntu 24.04 con [este archivo](.github/workflows/linux.yml). En otra máquina temporal instala Atalaya y comprueba sus cuentas, permisos, canal, comandos, reinicio y desinstalación con [`check-install.sh`](scripts/linux/check-install.sh). Son máquinas virtuales, así que **no sirven para probar sensores reales**.

Para esto no hace falta ser administrador ni instalar smartmontools. Algunas pruebas leen datos del equipo, pero no cambian su hardware ni su configuración.

## Instalar, actualizar y desinstalar

> **Antes de instalar:** los archivos de Atalaya no están firmados. Si Smart App Control u otra directiva los bloquea, **no desactives la protección solo para probar Atalaya**. En un equipo de trabajo, consulta antes con quien lo administra.

### Qué cambia la instalación

- Crea cuatro servicios que se inician con Windows: `AtalayaCollector` (el principal), `AtalayaSmartReader` (el lector SMART), `AtalayaBmc` y `AtalayaUplink`. Los dos últimos no hacen nada hasta que configures un BMC o una consola central.
- Cada servicio usa su propia cuenta, sin contraseña. **Solo la cuenta del lector SMART se añade al grupo Administradores**, porque la necesita para leer todos los datos.
- Crea la tarea `\Atalaya\PruebasActivas`, que se ejecuta cada hora como SYSTEM. Con las pruebas activas desactivadas, que es lo predeterminado, termina sin hacer nada.
- Copia los programas en `C:\Program Files\Atalaya` y guarda la configuración y los datos en `C:\ProgramData\Atalaya`.
- Añade la app al menú Inicio y la configura para abrirse en la bandeja al iniciar sesión, para todos los usuarios.
- Registra los servicios en el registro de eventos de Windows.

No instala drivers.

### Comprobar la descarga

Las versiones de [Versiones](https://github.com/Arson123/atalaya/releases) las compila GitHub a partir del código de este repositorio, con [este archivo](.github/workflows/release.yml). Antes de descomprimir el ZIP:

```powershell
Get-FileHash .\atalaya-<versión>-win-x64.zip -Algorithm SHA256   # debe coincidir con SHA256SUMS.txt
gh attestation verify .\atalaya-<versión>-win-x64.zip -R Arson123/atalaya   # opcional, con GitHub CLI
```

`gh attestation verify` confirma que el ZIP salió de este repositorio y de ese flujo, sin cambios. No sustituye a la firma: Windows seguirá mostrando el aviso de SmartScreen.

### Instalar

1. Instala smartmontools. Sin él, los discos salen en Unknown:

   ```powershell
   winget install --id smartmontools.smartmontools --exact
   ```

   Atalaya solo usa `C:\Program Files\smartmontools\bin\smartctl.exe`. Antes de ejecutarlo, comprueba que un usuario normal no pueda reemplazarlo. Si esa ruta contiene un enlace, por ejemplo porque moviste la carpeta, no lo ejecuta y los discos salen en Unknown.

2. **Con el ZIP:** descárgalo, [compruébalo](#comprobar-la-descarga), descomprímelo y pasa al paso 4 desde esa carpeta. **Desde el código:** [compílalo y ejecuta las pruebas](#compilar-y-probar).

3. Solo desde el código: en la carpeta del proyecto, genera los tres programas:

   ```powershell
   dotnet publish src/Atalaya.Collector -c Release -r win-x64 --self-contained true -o publish/Collector
   dotnet publish src/Atalaya.SmartReader -c Release -r win-x64 --self-contained true -o publish/SmartReader
   dotnet publish src/Atalaya.App -c Release -r win-x64 --self-contained true -o publish/App
   ```

   Ocupan unos 400 MB porque incluyen .NET.

4. Revisa [`install.ps1`](scripts/windows/install.ps1). Después, abre PowerShell **como administrador** en la carpeta del proyecto o del ZIP y ejecútalo:

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\install.ps1
   ```

   `Bypass` solo se aplica a esta ejecución y no cambia la configuración de PowerShell. Si una directiva de tu organización bloquea el script, no intentes evitarla.

5. Cuando termine, abre **Atalaya** desde el menú Inicio, sin permisos de administrador.

### Actualizar

1. **Con el ZIP:** descarga el nuevo, descomprímelo en otra carpeta y pasa al paso 2. **Desde el código:** en la carpeta del proyecto, descarga los cambios y elimina los programas generados antes:

   ```powershell
   git pull
   Remove-Item -Recurse -Force .\publish
   ```

2. Si la nueva versión añade campos obligatorios a la configuración, añádelos a tu archivo. Si faltan, los servicios no podrán iniciarse.

3. Repite los pasos 3 a 5 de la instalación (con el ZIP, los pasos 4 y 5).

Se conservan la configuración, el historial y las alertas. Si la actualización falla, el instalador intenta recuperar la versión anterior e iniciar los servicios.

### Desinstalar

Abre PowerShell **como administrador** en la carpeta del proyecto:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\windows\uninstall.ps1
```

Elimina los servicios, los programas y los accesos directos, y quita la cuenta del lector del grupo Administradores. **Conserva la configuración, el historial y los registros** en `C:\ProgramData\Atalaya`.

Para borrar también esos datos, añade `-DeleteData`. **No se puede deshacer.**

smartmontools no se desinstala. En cada cuenta que haya usado la app puede quedar `%LOCALAPPDATA%\Atalaya\avisos.txt`, que solo contiene el número del último aviso mostrado.

## Uso

- **Ventana:** arriba, una frase con el estado del equipo, por ejemplo «Revisa la RAM» o «Todo bien», y cuántos datos se leyeron. A la izquierda, los componentes, con los problemas primero; a la derecha, el componente elegido, con una tarjeta por cada dato con problema: su nombre en palabras claras, el valor, el límite y el motivo. **Detalle técnico**, plegado, muestra el nombre técnico, el estado, la fuente, la fecha y el motivo completo de cada dato, y se puede copiar. Sigue el modo claro u oscuro del sistema y se puede usar con el teclado.
- **Bandeja:** al cerrar la ventana, la app sigue en la bandeja para avisarte. El icono es el logo de Atalaya con una insignia del estado, con su color y su símbolo (✓, !, ✕ o ?), y su texto dice el estado. Si eliges **Salir**, la app deja de mostrar avisos, pero los servicios siguen vigilando.
- **Avisos:** la app avisa de los problemas nuevos o que empeoran. También avisa si un dato sigue en Unknown durante 3 lecturas, salvo en las dos excepciones anteriores. Si hay varios avisos pendientes, los reúne en uno.
- **Primera lectura:** los datos que dependen de cambios en los discos salen en Unknown hasta el segundo informe SMART, unos 30 minutos después.

### Comandos para administradores

Si retiras RAM o un disco a propósito, acepta el cambio para que Atalaya deje de esperarlo. También puedes consultar su consumo. Estos comandos no modifican el hardware. Ejecútalos en PowerShell **como administrador**:

```powershell
$atalaya = "$env:ProgramFiles\Atalaya\Collector\Atalaya.Collector.exe"
& $atalaya --accept-memory       # Acepta los módulos de RAM actuales
& $atalaya --missing-disks       # Muestra los discos que faltan
& $atalaya --forget-disk "ID"    # Deja de esperar un disco retirado
& $atalaya --usage               # Muestra el consumo de esta versión
```

`--usage` suma el consumo del servicio principal, el lector SMART, los lectores y `smartctl`, aunque ya se hayan cerrado. No cuenta el tiempo en que el equipo está apagado o suspendido. Tampoco incluye la app ni el trabajo que hace WMI en sus propios procesos. Si falta la medición de un servicio, lo indica y no muestra el total. Para aceptar el resultado hacen falta al menos 168 horas, menos del 1 % de CPU de media y un máximo de 200 MB de memoria privada.

`--missing-disks` muestra números de serie. Bórralos antes de compartir el resultado. `--forget-disk` aún no se ha probado con un disco retirado de verdad.

## Configuración

Los valores predeterminados están en [`config/atalaya.json`](config/atalaya.json). Los servicios usan `C:\ProgramData\Atalaya\config\atalaya.json`, que solo pueden modificar los administradores. Haz una copia antes de editarlo. Después, reinicia los servicios en PowerShell **como administrador**:

```powershell
Restart-Service AtalayaSmartReader, AtalayaCollector
```

Si falta un campo, no se reconoce, está repetido o tiene un valor no válido, se rechaza todo el archivo. Los servicios no pueden funcionar y la app muestra Unknown. El motivo aparece en el registro **Aplicación** del Visor de eventos.

| Campo | Predeterminado | Uso |
|---|---:|---|
| `fastIntervalSeconds` | 60 | Segundos entre lecturas rápidas, de 10 a 60 |
| `smartIntervalSeconds` | 1800 | Segundos entre lecturas SMART, de 1800 a 86400 |
| `historyDays` | 90 | Días que se guarda el historial; no puede ser menor que `alertWindowDays` ni `crashWindowDays` |
| `alertWindowDays` | 30 | Días que se tiene en cuenta un crecimiento o evento |
| `standbyMaxAgeHours` | 24 | Horas que se conserva la última lectura de un disco en reposo |
| `unknownAlertCycles` | 3 | Lecturas Unknown seguidas antes de avisar; el estado cambia de inmediato |
| `recoveryCycles` | 3 | Lecturas OK seguidas para cerrar una alerta. Para volver a avisar de un Unknown, la fuente debe responder este número de veces seguidas |
| `memoryTestValidDays` | 90 | Días que vale una prueba limpia de RAM |
| `crashWindowDays` | 90 | Días en los que se cuentan los pantallazos |
| `thresholds` | Ver archivo | Límites de cada métrica |
| `modelThresholds` | Vacío | Límites para modelos concretos |
| `exportMetrics` | `false` | Escribe el archivo de métricas para Prometheus (ver «Integraciones») |
| `bmc` | Sin BMC | BMC que se lee por Redfish (ver «Servidores») |
| `expectedLinkMbps` | Vacío | Velocidad esperada, en Mbps, de cada adaptador Ethernet. Si no se indica, se usa la más alta registrada |

Cada umbral necesita un operador (`>`, `>=`, `<` o `<=`) y al menos un límite: `warning` o `critical`. Por ejemplo, para que un modelo avise antes del desgaste:

```json
"modelThresholds": {
  "MODELO-DEL-DISCO": {
    "nvme.percentage_used": { "operator": ">=", "warning": 80 }
  }
}
```

Para indicar la velocidad de un adaptador, usa su GUID. Puedes verlo con `Get-NetAdapter | Select-Object Name, InterfaceGuid`. No publiques tu GUID:

```json
"expectedLinkMbps": {
  "{GUID-DEL-ADAPTADOR}": 1000
}
```

La configuración puede ser más estricta que los límites del fabricante, **pero no más permisiva**.

## Linux (en desarrollo)

**En pruebas.** El servicio se ha instalado y probado en máquinas virtuales con Ubuntu 24.04. También se instaló, junto con la app, en un PC real con Ubuntu 24.04 y GNOME, arrancado desde una memoria USB sin instalar Linux (ver «Prueba en un PC real»). Solo se ha probado Ubuntu 24.04 en x64.

### Instalar en Linux

Necesitas `systemd`, Git y el SDK de .NET 10. Es recomendable instalar también `smartmontools` y `rasdaemon`; sin ellos, los discos y los errores Machine Check salen en Unknown. Lee antes el aviso sobre `rasdaemon` en [RAM y errores Machine Check](#ram-y-errores-machine-check).

```bash
sudo apt install smartmontools rasdaemon
git clone https://github.com/Arson123/atalaya.git Atalaya
cd Atalaya
dotnet publish src/Atalaya.Service.Linux -c Release -r linux-x64 --self-contained -o publish-linux
dotnet publish src/Atalaya.App.Linux -c Release -r linux-x64 --self-contained -o publish-linux/app
sudo bash scripts/linux/install.sh publish-linux
atalaya --status
```

- **Actualizar:** publica la nueva versión y vuelve a ejecutar `install.sh`. Conserva la configuración y el historial.
- **Desinstalar:** `sudo bash scripts/linux/uninstall.sh` conserva la configuración, el historial y las cuentas. Con `--delete-data` también los borra.
- **Comandos:** `atalaya --status` y `atalaya --usage` funcionan como usuario normal. Con `sudo`: `--memory-test passed|failed AAAA-MM-DD` (registra el resultado de Memtest86+ o MemTest86), `--accept-memory`, `--missing-disks` y `--forget-disk <ID>`. Estos comandos se ejecutan con la cuenta del servicio, para no cambiar los permisos del historial.
- **Configuración:** `/etc/atalaya/atalaya.json`, que solo puede modificar `root`. Después de editarla, reinicia el servicio con `sudo systemctl restart atalaya.service atalaya-reader.service`.
- **Registro:** `journalctl -u atalaya.service -u atalaya-reader.service`.
- **App:** si publicas también `publish-linux/app`, `install.sh` la instala con un acceso en el menú de aplicaciones y la inicia en la bandeja al iniciar sesión, para todos los usuarios. Es la misma app que en Windows y no necesita permisos especiales. Sin la app, el estado se consulta con `atalaya --status`.

### La app en Linux

- **Escritorio soportado:** solo **Ubuntu 24.04 con GNOME**, y todavía sin probar en un equipo real. Otros escritorios se añadirán cuando se prueben.
- **Bandeja:** usa StatusNotifierItem, que Ubuntu incluye. En GNOME sin la extensión AppIndicator no hay icono, pero la app sigue funcionando: los avisos llegan igual y la ventana se abre desde el menú.
- **Avisos:** usa `notify-send` (paquete `libnotify-bin`, incluido en Ubuntu), sin shell, con argumentos fijos y con el texto escapado. Si falta, el aviso no se pierde: sigue pendiente y se ve en la ventana.
- **Una sola copia por sesión:** si la abres otra vez, se muestra la misma ventana. Usa un socket en `$XDG_RUNTIME_DIR`, que solo puede usar tu usuario.
- **Lector de pantalla:** la ventana está preparada para Orca mediante AT-SPI2. La ventana actual todavía no se ha probado con Orca; la anterior sí (ver «Prueba en un PC real»).

| Parte | Cuenta | Permisos |
|---|---|---|
| `atalaya.service` | `atalaya` | **Ninguno.** Lee `/sys`, `/proc`, NVML, el informe del lector y su historial en `/var/lib/atalaya` |
| `atalaya-reader.service` | `atalaya-reader` | `CAP_SYS_RAWIO` (SMART de SATA), `CAP_SYS_ADMIN` (salud de NVMe, según el código de Linux) y `CAP_DAC_READ_SEARCH` (tabla SMBIOS), más el grupo `systemd-journal` (mensajes de `rasdaemon`). No es `root` |

- Los dos servicios usan las protecciones de `systemd`: sin red, sin poder ganar permisos, con el sistema de archivos en solo lectura y sin acceso a las carpetas personales. Si fallan, `systemd` los reinicia.
- El lector no recibe órdenes y solo ejecuta `smartctl` si solo `root` puede modificarlo, igual que en Windows. Su informe solo contiene datos; el servicio principal lo valida y lo rechaza si es antiguo.
- **`CAP_SYS_ADMIN` y `CAP_DAC_READ_SEARCH` son permisos amplios.** Se dan solo al lector por eso: sin ellos, la salud de los NVMe y los módulos de RAM saldrían en Unknown.
- El estado se envía por `/run/atalaya/snapshot.sock`. **Cualquier usuario local puede leerlo**, como en Windows: incluye el estado, los modelos y los identificadores de los discos. El servicio nunca lee lo que le envía un cliente, y `atalaya --status` comprueba con el kernel que el socket pertenece a la cuenta `atalaya`.

### Otros componentes en Linux

| Componente | Fuente |
|---|---|
| Discos | `smartctl`, en el lector. La lista de discos y su ID (`modelo:serie`) salen de udev. Un disco sin datos SMART sale en Unknown |
| Batería | `/sys/class/power_supply`. No se cuentan las baterías de otros aparatos, como un ratón |
| Red | `/sys/class/net`, solo adaptadores físicos. El ID es su posición física, no la dirección MAC |
| GPU NVIDIA | NVML (`libnvidia-ml.so.1`), solo si hay una GPU de NVIDIA. Las demás salen como «sin vigilancia» |
| Máquina virtual | Fabricante y modelo de `/sys/class/dmi/id` |

### CPU y sensores

| Dato | Resultado |
|---|---|
| Temperatura igual o superior a `crit` o `emergency`, o alarma de esos límites | **Critical** |
| Temperatura igual o superior a `max`, o alarma general o de `max` | **Warning** |
| Temperatura de la CPU igual o superior a un límite configurado para su modelo | **Warning** o **Critical** |
| Voltaje igual o superior a `crit`, igual o inferior a `lcrit`, o alarma de esos límites | **Critical** |
| Ventilador o voltaje por debajo de `min` o por encima de `max`, o alarma general o de esos límites | **Warning** |
| Reducción de velocidad de la CPU por temperatura (*throttling*) en 3 lecturas o más durante 1 hora | **Warning** |
| Fallo del sensor, o un valor, límite o alarma que no se puede leer o no es válido | **Unknown** |
| Sin límites ni alarmas, o con todos los límites sin configurar | Solo se muestra el valor, **nunca OK** |

- **Límites y alarmas:** son los del chip y, en la temperatura de la CPU, también los configurados para su modelo. Cuenta el resultado más grave. Un dato no válido impide el OK, pero no oculta una alarma ni un límite superado. La excepción es un fallo del sensor (`fault`): se descarta su valor y solo cuentan las alarmas críticas. En las temperaturas y los ventiladores, un límite de 0 significa que no está configurado. En los voltajes, solo si `min` y `max`, o `lcrit` y `crit`, son 0.
- **Alarmas sin límites configurados:** si el límite de una alarma no está configurado, la alarma se muestra sin cambiar el estado, **también si es crítica**. La alarma general se trata igual, salvo que quede otro límite configurado. Esta regla se cambió tras la prueba en un PC real: los sensores de los módulos de RAM (`jc42`) tenían sus límites en 0 °C y sus alarmas activas.
- **Chips sin dirección fiable:** si varios tienen el mismo nombre, como los sensores de cada módulo de RAM, se numeran (`(2)`, `(3)`…) para que ninguno oculte a otro. El número puede cambiar entre arranques.
- **CPU:** se identifica por el chip y la etiqueta, nunca por el número de `hwmon` o `temp`. En Intel (`coretemp`) se usan `Package id`, `Physical id` y `Core`; en AMD (`k10temp`), `Tdie` y `Tccd`. `Tctl` no es una temperatura real, así que se muestra como valor de control. Los demás sensores de esos chips se muestran, pero no cuentan como temperatura de la CPU.
- **Límites por modelo de CPU:** cada procesador tiene su propio máximo, así que no hay un límite común. Se configuran en `modelThresholds`, con el nombre que Linux muestra en `model name` de `/proc/cpuinfo` y la métrica `cpu.temperature`. Solo se aplican a las temperaturas reales, nunca a `Tctl`. La configuración incluye el Ryzen 7 3700X: **Warning** desde 85 °C, una propuesta propia para avisar con margen, y **Critical** desde 95 °C, el máximo que indica AMD. Para otro procesador, consulta su máximo en la web del fabricante:

  ```json
  "modelThresholds": {
    "AMD Ryzen 7 3700X 8-Core Processor": {
      "cpu.temperature": { "operator": ">=", "warning": 85, "critical": 95 }
    }
  }
  ```

- **Sin nada que evaluar:** si se reconoce la CPU, pero ni el chip ni la configuración dan límites para su temperatura, ese dato sale como no soportado y el mensaje indica el modelo y cómo añadirlos. Si no se reconoce ningún sensor de la CPU, sale como fallo, porque puede faltar el controlador. Los demás sensores salen como no soportados si la lista se puede leer, pero no hay ninguno que se pueda evaluar. En los tres casos baja la cobertura, pero **solo el fallo de la CPU cambia el estado general a Unknown**, salvo que ya sea Warning o Critical.
- **Sensores que faltan:** si un sensor con una dirección fiable desaparece o pierde sus límites y alarmas, sale en Unknown. Se deja de esperar cuando pasan los días de `historyDays`. Los sensores sin una dirección fiable, como los de USB, no se comparan con lecturas anteriores.
- ***Throttling*:** solo se leen los contadores de Intel. Los contadores no se suman, porque el del procesador completo se repite en cada CPU. Cada lectura con algún aumento cuenta una vez y solo se comparan lecturas de la misma CPU y del mismo arranque. El aviso tiene en cuenta los últimos `alertWindowDays` días.
- **Configuración:** los valores predeterminados están en [`config/atalaya.linux.json`](config/atalaya.linux.json). El límite de *throttling* es `cpu.throttling.count_1h`. La configuración de Windows no cambia.

**Limitaciones conocidas:**

- El voltaje mostrado es el que mide el chip y **puede no ser el real**, porque la conversión depende de la placa base.
- Algunos chips dan la temperatura en milivoltios y Linux no indica cuáles. En ese caso, el valor mostrado no es una temperatura real.
- La alarma crítica de Intel puede seguir activa aunque baje la temperatura, porque el controlador no la borra.
- Los Ryzen no ofrecen el límite `max`, y solo algunos ofrecen `crit`. En los AMD anteriores, el sensor no tiene etiqueta y su valor es relativo. Por eso no cuenta como temperatura real, y la temperatura de la CPU sale en Unknown. Sin límites configurados para su modelo, un Ryzen tampoco puede salir en OK.
- Si apagas un núcleo manualmente, Linux puede quitar su sensor y Atalaya lo mostrará en Unknown. Un sensor desactivado también sale en Unknown.

### RAM y errores Machine Check

| Dato | Resultado |
|---|---|
| Error de RAM no corregido (`ue_count` de EDAC) o error Machine Check no corregido | **Critical** durante `alertWindowDays` días |
| 10 errores de RAM corregidos o más en 24 horas, por módulo o sin ubicación | **Warning** durante `alertWindowDays` días |
| 5 errores Machine Check corregidos o más en 1 hora | **Warning** durante `alertWindowDays` días |
| Faltan módulos o memoria respecto a la referencia | **Warning** |
| No hay una prueba de memoria de los últimos `memoryTestValidDays` días | **Unknown** |
| La última prueba con resultado encontró errores | **Critical** hasta que haya una prueba limpia posterior |
| Contador ilegible, módulo o controlador de EDAC que desaparece, error Machine Check sin gravedad conocida o `rasdaemon` sin confirmar | **Unknown** |

- **EDAC:** son los contadores de errores de RAM de Linux. Solo existen con RAM ECC y un controlador compatible. Si hay ECC, o no se puede confirmar que no lo hay, y faltan los contadores, sale como fallo. Si SMBIOS confirma que no hay ECC, se indica que no hay detección en tiempo real.
- **Reinicios:** los contadores de EDAC empiezan en 0 al cargar su controlador. Por eso cuentan los errores de la primera lectura y los que aparecen tras un reinicio. Si Atalaya estuvo parado, todos los errores nuevos cuentan en su siguiente lectura.
- **Ubicación:** se muestra la etiqueta del módulo. Si es una posición lógica (contiene `#`), se indica «ubicación física desconocida». **Atalaya no adivina qué ranura corresponde a cada contador.** Antes de cambiar un módulo, comprueba la etiqueta con el manual de la placa.
- **Límite de errores corregidos:** 10 en 24 horas es el valor predeterminado de [`mcelog`](https://github.com/andikleen/mcelog/blob/master/mcelog.conf), pensado para DDR3 de servidor de 2009 y 2010. Se puede cambiar con `memory.ce_24h`. Los demás límites son `memory.ue`, `cpu.mce.uncorrected` y `cpu.mce.corrected_1h`.
- **Pruebas de memoria:** Linux no recibe el resultado de Memtest86+ ni de MemTest86. Un administrador debe registrarlo a mano con `sudo atalaya --memory-test`, y la app indica que se registró así. **Atalaya no puede comprobar que el resultado sea cierto.**
- **Errores Machine Check:** se leen los mensajes de `rasdaemon` en el registro del sistema, no su base de datos: según el código de su versión 0.8.0, bloquearla puede hacer que pierda errores. Solo cuentan los mensajes que el sistema marca como de `rasdaemon.service`, de `root` y de su salida. Se usa el código de estado del error, no su descripción. Aparecen en la CPU porque los informa el procesador, aunque la causa puede ser otra, como la RAM. No se asignan a ningún módulo.
- **`rasdaemon` debe estar activo** y su arranque actual debe indicar que recibe los errores Machine Check. Si no, sale como fallo. Atalaya no lo instala ni cambia su configuración.

> **⚠️ Antes de instalar `rasdaemon`:** según su configuración, puede dejar de usar zonas de la RAM con errores. La configuración de ejemplo de su versión 0.8.0 usa `PAGE_CE_ACTION="soft"`. Revisa la del paquete de tu distribución.

**Limitaciones de la RAM y los errores Machine Check:**

- Un error grave puede detener el equipo antes de que se guarde, por ejemplo con `panic_on_ue`.
- Si el registro del sistema no se guarda en el disco, se pierde al reiniciar. Con muchos mensajes, `systemd` también puede descartar algunos.
- Los módulos se identifican por su posición en EDAC. Si cambias uno, su alerta puede seguir hasta que pasen `alertWindowDays` días.

### Prueba en un PC real

El 02/12/2026 se arrancó Ubuntu 24.04.5.1 (Linux 7.0) desde una memoria USB, sin instalarlo, en un PC con una placa ASUS PRIME X570-P, un Ryzen 7 3700X y dos módulos DDR4 sin ECC. Se ejecutaron los lectores y las reglas, y se instaló `rasdaemon` solo en esa sesión.

- **CPU:** se leyeron `Tctl`, como valor de control, y `Tccd1`, como temperatura. El chip no da límites, así que se añadieron los de ese modelo: con ellos, la CPU salió en OK. Linux no ofrece contadores de *throttling* en AMD.
- **Discos:** Linux muestra los SSD SATA como `scsi` y, con ese tipo, `smartctl` no leía SMART. Ahora se leen con `-d sat,auto`, y los dos SSD se leyeron como `root`, con la cuenta del lector y dentro del servicio. La memoria USB de arranque sale en Unknown, porque `smartctl` no la detecta.
- **Servicio y app:** pasaron todas las comprobaciones de `check-install.sh`. La ventana, el icono en la barra, los avisos, una sola copia, el teclado y Orca funcionaron en GNOME. Consumo máximo: 91 MB el servicio y 29 MB el lector.
- **RAM:** SMBIOS indicó los dos módulos y que no hay ECC, y Linux no creó contadores de EDAC. `rasdaemon` confirmó que recibe los errores Machine Check; no hubo ninguno.
- **Fallos corregidos:** los sensores de los módulos de RAM salían en Critical por tener sus límites en 0 °C, y uno ocultaba al otro. Además, un mensaje de inicio de `rasdaemon` contaba como error Machine Check sin gravedad conocida.
- **No se probó:** los sensores de la placa (ventiladores y voltajes) no aparecieron, porque Linux no cargó su controlador, y no se cambió ninguna opción para forzarlo. Tampoco se probaron la RAM ECC, errores reales, Intel, NVMe, HDD ni la batería. La GPU salió en Unknown, porque la sesión usó el controlador libre `nouveau`, que no incluye NVML.

Estas reglas se basan en la documentación y el código de Linux 6.8: [`hwmon`](https://www.kernel.org/doc/html/v6.8/hwmon/sysfs-interface.html), [`coretemp`](https://www.kernel.org/doc/html/v6.8/hwmon/coretemp.html), [`k10temp`](https://www.kernel.org/doc/html/v6.8/hwmon/k10temp.html) y [*throttling*](https://github.com/torvalds/linux/blob/v6.8/drivers/thermal/intel/therm_throt.c) y [EDAC](https://www.kernel.org/doc/html/v6.8/admin-guide/ras.html). También en el [código de `rasdaemon`](https://github.com/mchehab/rasdaemon) 0.8.0 y 1.0.1.

## Servidores: BMC por Redfish (en desarrollo)

**En pruebas.** Solo se ha probado con datos de ejemplo y con el [simulador oficial de DMTF](https://github.com/DMTF/Redfish-Mockup-Server), no con un servidor real.

En un servidor, Atalaya puede leer el BMC (iDRAC, iLO, XCC…) por Redfish: el estado (`Status.State`, `Health` y `HealthRollup`) de sistemas, chasis, procesadores, memoria, discos, fuentes de alimentación, ventiladores y sensores, y el registro de eventos. Si el BMC no tiene `PowerSubsystem` o `ThermalSubsystem`, se usan `Power` y `Thermal`, sus versiones anteriores.

### Configurar
1. Comprueba la huella del certificado del BMC. Este comando conecta sin enviar credenciales:
   ```
   sudo atalaya --show-bmc-certificate https://192.0.2.10
   ```
   En Windows, como administrador: `"C:\Program Files\Atalaya\Collector\Atalaya.Collector.exe" --show-bmc-certificate https://192.0.2.10`. Compárala con la que muestra la interfaz del BMC.
2. Guarda el BMC. Solo se acepta `https` con una dirección IP:
   ```
   sudo atalaya --set-bmc https://192.0.2.10 AB:CD:…
   ```
3. Guarda el usuario y la contraseña. Se piden sin mostrarlos y **nunca se aceptan como argumento**:
   ```
   sudo atalaya --set-bmc-credential
   ```

Para dejar de leerlo: `--forget-bmc` y `--forget-bmc-credential`. En la configuración, `bmc.intervalSeconds` (300 por defecto, entre 60 y 3600) fija cada cuánto se lee.

### Seguridad
- **Un servicio aparte** (`atalaya-bmc` en Linux, `AtalayaBmc` en Windows), sin permisos especiales, es el único de Atalaya con red y el único que recibe la contraseña. Deja un informe que el servicio principal valida; el servicio principal sigue sin red.
- **La contraseña nunca está en la configuración, los registros, el informe ni la app.**
  - En Linux se cifra con `systemd-creds` (TPM2 si existe y la clave de la máquina) y systemd solo la entrega a `atalaya-bmc`.
  - En Windows se cifra con DPAPI de la máquina, en un archivo que solo pueden leer Administradores, SYSTEM y `AtalayaBmc`. **Límite:** DPAPI de máquina permite descifrarla a cualquier proceso que pueda leer el archivo; la protegen sus permisos.
- **Certificado:** solo se acepta el que tiene la huella configurada. Si cambia, por ejemplo tras actualizar el firmware del BMC, Atalaya no se conecta, no envía la contraseña y lo muestra en Unknown.
- **Red:** solo HTTPS, sin redirecciones, solo rutas `/redfish/v1` del mismo BMC, con 10 s por petición, 1 MB por respuesta y como máximo 2.000 recursos y 1.000 entradas de registro por lectura. En Linux, systemd bloquea la red del servicio salvo la IP del BMC. **En Windows no se limita**, porque exigiría cambiar el firewall.
- **Autenticación básica** en cada petición. Un BMC que la tenga desactivada, como algunos iDRAC recientes, saldrá en Unknown con «credenciales rechazadas».

### Reglas
| Dato | Resultado |
|---|---|
| `Health` o `HealthRollup` = `Critical` | **Critical** |
| `Health` = `Warning` | **Warning** |
| `Health` = `OK` y el recurso activo | OK |
| Ranura vacía (`State` = `Absent`) | No se espera |
| Recurso apagado, de reserva o en pruebas | Se muestra, **nunca OK** |
| `Health` ausente o desconocido | **Unknown** |
| BMC sin respuesta, huella distinta, credenciales rechazadas o lectura incompleta | **Unknown**, con el motivo; los recursos ya conocidos también |
| Eventos `Critical` en el registro en los últimos `alertWindowDays` días | **Warning**, para revisarlo (`bmc.log.critical_count`). Un evento antiguo no indica un fallo actual. Los eventos con fecha futura no cuentan |

Cada dato aparece en su componente: procesadores en CPU, memoria en RAM, discos en Discos (con el mismo ID que SMART), ventiladores y sensores en Sensores, y fuentes de alimentación, sistemas, chasis y registro en **Alimentación**. Sin BMC configurado no aparece nada nuevo.

### Servidores: datos del sistema (RF-SRV-04)

El BMC ve el hardware aunque el sistema esté caído; el sistema operativo ve lo que el BMC no ve. Atalaya los combina sin duplicar avisos:

| Herramienta | Qué aporta | Cómo encaja |
|---|---|---|
| BMC (Redfish) | Estado de cada componente según el servidor | Lo lee el servicio del BMC (ver arriba) |
| `rasdaemon` | Errores de RAM y de procesador (Machine Check) | Atalaya ya los lee en Linux |
| `node_exporter` | Uso del sistema: CPU, memoria, disco y red | Complementa a Atalaya y publica sus métricas (ver «Integraciones») |
| `smartctl_exporter` | SMART para Prometheus | Atalaya no lo usa como fuente: ya lee SMART con `smartctl`, sin otra conexión. Pueden convivir |

**Sin avisos duplicados:**
- **En Atalaya:** si un disco ya tiene un aviso activo por SMART, el BMC no genera otro aviso del mismo disco con igual o menor gravedad, y al revés. Su lectura se sigue viendo en la app. Si es más grave, sí avisa. Dos problemas distintos de la misma fuente siguen avisando por separado.
- **En Alertmanager:** el ejemplo incluye una regla que silencia los avisos de disco de `smartctl_exporter` cuando Atalaya ya avisó del mismo equipo. Necesita una etiqueta común del equipo, por ejemplo `host`, en las dos fuentes. **No se ha probado con un Alertmanager en marcha.**

## Consola central (en desarrollo)

**En pruebas.** Solo se ha probado con la consola y un equipo en la misma máquina temporal del Ubuntu de GitHub, no con una flota real en red.

Cada equipo puede enviar su estado a una consola central de la organización, que permite analizar la flota por **modelo, firmware y lote** (RNF-HIS-03).

```text
Equipo: servicio principal ─canal local─> atalaya-uplink ──HTTPS + token──> atalaya-console (Linux) ──> SQLite
```

- **En los equipos no se abre ningún puerto:** cada equipo envía su estado; la consola nunca pregunta ni **envía órdenes** (RNF-ARQ-04).
- **Cada equipo se autentica** con un token propio de 32 bytes aleatorios. La consola **solo guarda su SHA-256**, lo compara en tiempo constante y puede revocarlo (RNF-SEG-06).
- **El equipo comprueba la consola** con la huella fija de su certificado: si no coincide, no envía el token.
- **El servicio de envío** (`atalaya-uplink` en Linux, `AtalayaUplink` en Windows) no tiene permisos especiales, lee el estado por el canal local, como la app, y es el único que tiene el token, cifrado como la contraseña del BMC. En Linux, su red solo llega a la IP de la consola.
- **Qué se envía:** el mismo estado que ve la app, con los identificadores de hardware y el firmware de los discos (`smartctl`) y de los recursos del BMC (Redfish). **No incluye** el nombre del equipo ni el del usuario: la consola usa el nombre que le da el administrador.

### Instalar la consola (Linux)
```
dotnet publish src/Atalaya.Console -c Release -r linux-x64 --self-contained -o publicado-consola
sudo bash scripts/linux/install-console.sh publicado-consola
sudo atalaya-console --create-certificate 192.0.2.20      # la IP con la que se conectarán los equipos
sudo systemctl start atalaya-console
sudo atalaya-console --add-agent servidor-1 --lote compra-2026-03   # muestra el token una sola vez
```
La consola escucha en el puerto 8443 de todas las direcciones (`/etc/atalaya-console/console.json`). **Protégela con el firewall de la organización**: solo los equipos deberían poder conectarse.

### Configurar cada equipo
```
sudo atalaya --show-certificate https://192.0.2.20:8443   # compara la huella con la de la consola
sudo atalaya --set-console https://192.0.2.20:8443 AB:CD:…
sudo atalaya --set-console-token                           # pide el token sin mostrarlo
```
En Windows, los mismos comandos con `Atalaya.Collector.exe`, como administrador. Para dejar de enviar: `--forget-console`.

### Consultar la flota
| Comando | Uso |
|---|---|
| `atalaya-console --list-agents` | Equipos, lote, estado, cobertura y último envío |
| `atalaya-console --report --by model` | Unidades (discos, módulos, GPU…) de cada modelo, con sus estados |
| `atalaya-console --report --by firmware` | Lo mismo, separado por versión de firmware |
| `atalaya-console --report --by lote` | Equipos de cada lote y sus estados |
| `atalaya-console --revoke-agent <nombre>` | Revoca el token de un equipo |

Todos admiten `--format text|csv|json`. **Un equipo sin envíos en los últimos 10 minutos sale «sin datos», nunca como OK.**

**Límites:**
- **Sin cola:** si la consola está caída, se pierden los estados de ese tiempo. Cada equipo sigue vigilando y avisando por su cuenta.
- **Token robado:** permitiría enviar datos falsos de ese equipo, pero no leer nada ni dar órdenes; revócalo.
- La consola guarda el último estado de cada equipo; la evolución está en el historial de cada equipo.
- En Windows no se limita la red del servicio de envío. La consola solo funciona en Linux.

## Integraciones

**En pruebas.** Las reglas y la configuración de ejemplo se comprueban con las herramientas oficiales de Prometheus, pero no se han probado con el Prometheus, el Alertmanager, el Zabbix o el SIEM de una organización.

Atalaya **no usa la red** para esto: escribe un archivo y deja que las herramientas de la organización lo recojan.

### Prometheus y Alertmanager
1. Activa `"exportMetrics": true` en la configuración. En cada ciclo, Atalaya escribe `atalaya.prom`:
   - **Linux:** `/run/atalaya/atalaya.prom`, en memoria. Configura node_exporter con `--collector.textfile.directory=/run/atalaya`.
   - **Windows:** `C:\ProgramData\Atalaya\metrics\atalaya.prom`, que solo leen Administradores y SYSTEM. Configura windows_exporter con `--collector.textfile.directories=C:\ProgramData\Atalaya\metrics`.
2. Añade a Prometheus las reglas de [`deploy/prometheus/atalaya-rules.yml`](deploy/prometheus/atalaya-rules.yml).
3. Configura Alertmanager como en [`deploy/prometheus/alertmanager-example.yml`](deploy/prometheus/alertmanager-example.yml), con tus receptores (PagerDuty, correo, tickets…).

| Métrica | Contenido |
|---|---|
| `atalaya_machine_status` y `atalaya_component_status{component}` | Estado: 0 OK, 1 Warning, 2 Critical, 3 Unknown (RG-01) |
| `atalaya_reading_status{component,metric}` | Peor estado de cada métrica en su componente |
| `atalaya_coverage_read` y `atalaya_coverage_expected` | Cobertura (RG-05) |
| `atalaya_last_update_timestamp_seconds` | Fecha de los datos |
| `atalaya_info{version}` | Versión |

**No incluye números de serie ni otros IDs de hardware**, ni los datos no soportados o sin lector, que son limitaciones conocidas.

| Alerta | Condición | Envío (RNF-LOG-03) |
|---|---|---|
| `AtalayaCritical` | Alguna lectura en Critical durante 1 minuto | **Guardia** |
| `AtalayaWarning` | Alguna lectura en Warning durante 5 minutos | Soporte |
| `AtalayaUnknown` | Alguna lectura en Unknown durante 5 minutos. No confirma un fallo, pero hay que revisarlo | Soporte |
| `AtalayaSinDatos` | Atalaya no actualiza sus datos desde hace más de 10 minutos | Soporte |

La espera (`for:`) evita avisar por un solo ciclo, y Alertmanager agrupa los avisos y no los repite (RNF-LOG-02). **Límites:**
- Sin Prometheus y Alertmanager no hay envío por gravedad; la app sigue avisando en el propio equipo.
- Si el archivo desaparece, por ejemplo con el servicio parado en Linux, `AtalayaSinDatos` no salta. Para detectarlo, usa `node_textfile_mtime_seconds` o una regla `absent()` para cada equipo.

### Zabbix
Crea un elemento «agente HTTP» que lea `/metrics` de node_exporter o windows_exporter y aplica el preprocesamiento «Prometheus pattern» a las métricas `atalaya_*`. **No se ha probado con un Zabbix real.**

### SIEM
Atalaya ya escribe un registro **JSON Lines** con cada cambio de estado, un archivo por día (`atalaya-AAAAMMDD.jsonl`):
- **Linux:** `/var/lib/atalaya/logs`. Solo pueden leerlo `root` y la cuenta `atalaya`.
- **Windows:** `C:\ProgramData\Atalaya\data\logs`. Solo pueden leerlo Administradores, SYSTEM y el servicio.

Cada línea incluye el componente, el ID estable, la métrica, el valor, el límite y su fuente, el estado, la fuente del dato, la fecha y la versión (RNF-LOG-01). El agente del SIEM (Elastic Agent, Splunk Universal Forwarder, Wazuh…) puede recoger esa carpeta. **Esos registros sí incluyen los IDs de hardware**: tenlo en cuenta antes de enviarlos fuera del equipo.

### Consolas de los fabricantes
Atalaya no reimplementa Dell SupportAssist, HPE ni Lenovo XClarity (RNF-LOG-05): siguen a cargo de la garantía, el firmware y los casos de soporte. El BMC se lee directamente por Redfish (ver «Servidores»). **Falta probarlo junto a una consola real.**

## Pruebas activas (en desarrollo)

El catálogo tiene los autotests SMART, el diagnóstico de memoria fuera del sistema y, en Linux, el diagnóstico de GPU con DCGM. El autotest SMART corto se ha ejecutado de verdad en un PC con dos SSD SATA. Los demás solo se han probado con programas simulados y en la máquina virtual de GitHub.

Una prueba activa hace trabajar al hardware, por ejemplo un autotest SMART. Por eso Atalaya las trata aparte:

- **Desactivadas por defecto** (RF-ACT-01). Hace falta `"enabled": true` **y** que la prueba esté en `allowed`:
  ```json
  "activeTests": {
    "enabled": false,
    "allowed": [],
    "maintenanceWindow": { "days": ["saturday"], "start": "02:00", "end": "05:00" }
  }
  ```
  La ventana usa la hora local del equipo y puede cruzar la medianoche, por ejemplo de `23:00` a `03:00`. Los días van en inglés.
- **Solo un administrador las pide:** `sudo atalaya --run-test <prueba> [destino]` en Linux, o `Atalaya.Collector.exe --run-test <prueba> [destino]` como administrador en Windows. La ejecuta el propio comando: **ningún servicio recibe órdenes** y la app sigue siendo de solo lectura.
- **Antes de empezar** se muestran la duración estimada, el impacto y el riesgo, y hay que escribir «sí» (RF-ACT-02). Sin una terminal para confirmar, se rechaza. Fuera de la ventana de mantenimiento se avisa antes de pedir la confirmación.
- **Programadas:** con `--scheduled`, solo se ejecutan dentro de la ventana; fuera, se omiten y se registran como omitidas. Para los autotests SMART, el sistema ya las programa: ver «Autotests SMART».
- **Cancelar** (RF-ACT-03): Ctrl+C durante la prueba, o `--cancel-test <prueba> [destino]` desde otra terminal. Las dos detienen también la prueba en el hardware.
- **Una sola a la vez** por equipo.
- **Nunca modifican datos** (RF-ACT-05): el catálogo no puede contener pruebas que escriban en los discos, y una prueba automática lo comprueba.
- **Registro** (RF-ACT-08): cada petición, también las rechazadas, queda en `/var/lib/atalaya/active-tests.jsonl` o `%ProgramData%\Atalaya\data\active-tests.jsonl`, en JSON Lines. Incluye la prueba, el destino, **la cuenta del sistema que la pidió** (o «programada»), las fechas, la duración y el resultado: `Passed`, `Failed`, `Cancelled`, `Skipped`, `Rejected`, `Error` o `StartedOffline`. Solo lo leen los administradores y el servicio.

### Autotests SMART

| Prueba | Qué hace | Duración |
|---|---|---|
| `smart.short` | Autotest corto: cada disco revisa sus componentes y parte de su superficie | La que indica cada disco; normalmente menos de 10 minutos |
| `smart.long` | Autotest largo: cada disco lee toda su superficie | La que indica cada disco: de decenas de minutos a varias horas |

- **Solo leen:** el disco no cambia ningún dato. Se ejecutan con `smartctl -t short` o `-t long`, a la vez en todos los discos, o solo en el indicado, que debe estar en la lista de `smartctl --scan`.
- **Qué discos los admiten:** la mayoría de los SATA y NVMe. Algunos adaptadores USB y controladoras RAID no; esos discos salen como «no admite autotests», que no cuenta como fallo. Si ningún disco los admite, el resultado es `Error`.
- **Mientras duran**, los discos no entran en reposo y van algo más lentos. Un autotest que tarde más del doble de lo previsto, más 5 minutos, se detiene y se registra como `Error`.
- **NVMe:** `smartctl` no indica cuánto dura el autotest largo de NVMe, así que se calculan 2 horas.
- **Resultado:** `Failed` si algún disco encuentra errores, con el nombre, el modelo y el resultado de cada disco (sin números de serie). La app también lo muestra en el siguiente informe SMART, porque ya lee el registro de autotests de cada disco.
- **Programados:** el largo cada 30 días y el corto cada 7. El largo cuenta también como corto. Basta con activarlos y permitirlos:
  ```json
  "activeTests": {
    "enabled": true,
    "allowed": ["smart.short", "smart.long"],
    "maintenanceWindow": { "days": ["saturday"], "start": "02:00", "end": "05:00" }
  }
  ```
  Cada hora, el temporizador `atalaya-active-tests.timer` (Linux) o la tarea `\Atalaya\PruebasActivas` (Windows, como SYSTEM) ejecuta `--run-scheduled-tests`. Solo inicia un autotest si:
  1. está dentro de la ventana de mantenimiento;
  2. el equipo está conectado a la corriente: con batería y sin cargador, no se inicia;
  3. toca: un intento cancelado se repite en la siguiente ventana, y uno correcto, con fallos o con error espera a su turno;
  4. cabe en lo que queda de ventana, según el disco más lento. Si no cabe, se registra como `Skipped`.

  Si al acabar la ventana sigue en marcha, se detiene en el disco y se registra como `Cancelled`. Mientras no toque nada, no escribe en el registro.

### Diagnóstico de memoria fuera del sistema

`--offline-diagnostic memory [--case <texto>]`, como administrador (RF-ACT-07). Prueba la RAM fuera del sistema operativo, así que el equipo se reinicia y no se puede usar mientras dura.

- **Solo con un motivo:** síntomas o un caso de soporte abierto. Son síntomas un dato de RAM en Warning o Critical (pantallazos, WHEA 47, errores de EDAC, módulos que faltan o una prueba con errores) y los errores graves de la CPU (WHEA 18 o un Machine Check no corregido). Los lee del servicio, por el mismo canal que la app. Si el servicio no responde, hace falta `--case`.
- **Caso de soporte:** hasta 64 caracteres, sin saltos de línea, por ejemplo `--case INC-2026-0042`. Queda en el registro.
- **Autorización:** como las demás pruebas, con `"allowed": ["memory.offline"]` y la confirmación «sí». **Nunca se programa.**
- **Windows:** abre el Diagnóstico de memoria de Windows, que pregunta si reiniciar ahora o en el próximo arranque. Atalaya lee el resultado al volver, como hasta ahora.
- **Linux:** no reinicia nada. Explica cómo arrancar Memtest86+ desde el menú de arranque y cómo registrar el resultado con `sudo atalaya --memory-test`.
- **Registro:** `StartedOffline` («iniciada fuera del sistema»), con los síntomas o el caso. Atalaya no ve el final del diagnóstico.

### Diagnóstico de GPU con DCGM (solo Linux)

Para GPU NVIDIA de servidor, con [DCGM](https://docs.nvidia.com/datacenter/dcgm/latest/user-guide/dcgm-diagnostics.html) instalado (`/usr/bin/dcgmi`) y su servicio `nv-hostengine` en marcha (RF-ACT-06). Atalaya no instala DCGM. En las GPU GeForce, DCGM tiene funciones limitadas.

| Prueba | Qué hace | Duración, según NVIDIA |
|---|---|---|
| `gpu.dcgm.1` | Rápida: el software, el controlador y la configuración | Unos segundos |
| `gpu.dcgm.2` | Media: además, pruebas cortas de PCIe, memoria y cálculo | Unos 2 minutos |
| `gpu.dcgm.3` | Larga: además, pruebas de esfuerzo de memoria, cálculo y energía | Unos 15 minutos |

- **Uso:** `sudo atalaya --run-test gpu.dcgm.2 [GPU]`, donde `GPU` es su número (0, 1…). Sin número, se prueban todas. Ejecuta `dcgmi diag -r <nivel> -j`. **Nunca se programa**, y hay que permitirla en `allowed`.
- **Niveles 2 y 3:** ocupan la GPU por completo. Solo empiezan si NVML confirma que la GPU no tiene procesos de cálculo ni gráficos. Si los tiene, o no se puede comprobar, se rechazan (`Rejected`).
- **Resultado:** `Failed` si alguna prueba de DCGM falla, con su nombre. Las pruebas con aviso u omitidas se anotan. Si `dcgmi` no está, no responde o su resultado no se entiende, es `Error`, nunca `Passed`. Solo se guardan los nombres de las pruebas: los mensajes de DCGM pueden incluir números de serie.
- **Cancelar:** Ctrl+C o `--cancel-test gpu.dcgm.2` detienen el diagnóstico en `nv-hostengine`, como hace `dcgmi`.

## Seguridad y privacidad

- **Solo lectura:** la app no puede enviar comandos al servicio ni al hardware. Antes de aceptar los datos, comprueba que el canal pertenezca a la cuenta del servicio.
- **Permisos mínimos:** la app y el servicio principal funcionan sin permisos de administrador. En las pruebas con dos SSD SATA, `smartctl` solo leyó todos los datos como administrador. Por eso, un lector pequeño y separado usa su propia cuenta del grupo Administradores. No recibe órdenes ni usa la red, y solo ejecuta `smartctl` con comandos fijos.
- **Sin puertos abiertos:** usa un canal local protegido con los permisos de Windows.
- **Archivos protegidos:** un usuario normal no puede abrir la configuración, el historial, los registros ni los informes SMART.
- **Identificadores visibles:** los usuarios que hayan iniciado sesión en el equipo pueden recibir el resumen del servicio, que incluye identificadores de hardware, como números de serie.
- **Sin drivers propios ni de terceros:** WinRing0 está prohibido.
- **Datos locales:** por defecto, Atalaya no envía datos a otros equipos. El historial y los registros incluyen identificadores de hardware, pero no datos personales, contenido de archivos ni volcados de memoria.
- **Pruebas activas:** su registro guarda el nombre de la cuenta del sistema que pidió cada una, porque lo exige RF-ACT-08. No sale del equipo.
- **Consola central (opcional):** si se configura, el estado del equipo, **con sus identificadores de hardware y el firmware**, se envía a la consola de la organización, cifrado con TLS y con el token del equipo. No se envía el nombre del equipo ni el del usuario. Ver «Consola central».

Antes de compartir registros, capturas o resultados de `smartctl`, **borra los números de serie, WWN, UUID, GUID, direcciones MAC y nombres de usuario**.

## Limitaciones

Atalaya puede reducir las sorpresas, pero **no puede predecir todas las fallas**. OK no es una garantía: haz copias de seguridad y usa redundancia cuando sea necesario.

- **SMART:** es una señal estadística. Según estudios de [Google](https://www.usenix.org/legacy/events/fast07/tech/full_papers/pinheiro/pinheiro_html/index.html) y [Backblaze](https://www.backblaze.com/blog/what-smart-stats-indicate-hard-drive-failures/), una parte importante de las fallas de disco ocurre sin aviso previo: entre el 23 % y más del 50 %, según el estudio.
- **Atributos SMART 187 y 188:** los reportan casi solo los discos Seagate.
- **`percentage_used` en NVMe:** es una estimación del fabricante. Superar el 100 % no implica una falla inminente.
- **macOS:** lo previsto se basa en herramientas de la comunidad, no en documentación de Apple.

Además, en esta versión para Windows:

- No se muestra la temperatura de la CPU. Solo se avisa de los límites de velocidad que el firmware comunica a Windows (evento 37 de `Kernel-Processor-Power`, [KB 4043839](https://support.microsoft.com/help/4043839)): **Warning** con 3 episodios o más en 1 hora (`cpu.firmware_limit.count_1h`), durante `alertWindowDays` días. Los eventos que llegan con menos de 60 s de diferencia, uno por procesador lógico, cuentan como un episodio. El evento no indica si fue por calor, energía o configuración, como un plan de energía que no use el 100 % del procesador. Si el procesador se frena por su cuenta, por ejemplo al llegar a su temperatura máxima, Windows puede no registrarlo, así que el *throttling* sigue como «sin lector». Las configuraciones anteriores sin este límite usan 3.
- No se leen los ventiladores, los voltajes ni las temperaturas de la placa. Algunas placas solo los ofrecen mediante acceso directo al hardware (por ejemplo, la clase WMI `ASUSHW` de ASUS), que Atalaya no usa porque exige escribir en los registros del chip.
- Solo hay lector para las GPU NVIDIA.
- Los errores WHEA 18 y 19 aparecen en la CPU porque el procesador los informa, aunque la causa pueda ser otro componente.
- En los atributos SMART que vigila, Atalaya solo acepta nombres conocidos y valores que pueda comprobar. Los valores que combinan tres contadores solo se aceptan en los atributos 5 y 188, si el número y el texto de `smartctl` coinciden. El resto sale en Unknown, salvo que se confirme que el disco no usa el atributo.
- En las GPU NVIDIA Ada o posteriores, los límites de temperatura podrían dejar de estar disponibles. NVIDIA recomienda usar otra función para leerlos, que Atalaya aún no incluye.
- La app debe seguir en la bandeja para mostrar avisos.

## Solución de problemas

| Problema | Qué hacer |
|---|---|
| `dotnet` no se reconoce | Instala el SDK de .NET 10 y abre una terminal nueva |
| `dotnet --list-sdks` no muestra una versión 10 | Instala el **SDK**, no solo el *runtime* |
| Windows muestra el error `0x800711C7` | Una directiva de control de aplicaciones, como Smart App Control, bloqueó un archivo. Los archivos de Atalaya aún no están firmados. Consulta con quien administra el equipo y **no desactives la protección solo para probar Atalaya** |
| La app muestra «No hay datos recientes» | Ejecuta `Get-Service Atalaya*`. Los cuatro servicios deben aparecer como `Running`. Si no es así, revisa el registro **Aplicación** del Visor de eventos |
| Los discos salen en Unknown | Elige **Discos** en la app para ver el motivo. Puede que falte el segundo informe, que un disco esté en reposo o que `smartctl` falte o no esté protegido |
| La RAM sale en Unknown | Elige **RAM** para ver el motivo. Si falta una prueba vigente, guarda tu trabajo y abre `mdsched.exe`, que reinicia el equipo |
| La RAM sale en Warning por pantallazos | No demuestra que la RAM falle. Haz una prueba de memoria y revisa también los controladores |
| El instalador indica que existe `Atalaya.new` o `Atalaya.old` | Una instalación anterior se interrumpió. **No borres esas carpetas sin revisarlas**: `Atalaya.old` puede contener la última versión que funcionaba |
| El instalador rechaza `C:\ProgramData\Atalaya` | Esa carpeta o una de sus subcarpetas no es normal o pertenece a otra cuenta. Averigua quién la creó antes de continuar |

## Próximas etapas

1. Base común y Windows (**en pruebas**)
2. Linux (**en desarrollo**)
3. macOS
4. Servidores con BMC y consola central (**en desarrollo**)
5. Pruebas activas, siempre con autorización y posibilidad de cancelarlas (**en desarrollo**)

Falta firmar los archivos. Hasta entonces, las versiones para descargar son de prueba y Windows muestra el aviso de SmartScreen.

## Contribuir

La guía completa está en [CONTRIBUTING.md](CONTRIBUTING.md), en inglés; los *issues* se pueden escribir en español. Para informar de una vulnerabilidad, mira [SECURITY.md](SECURITY.md).

1. Abre un *issue* para explicar el problema o la propuesta.
2. Crea una rama y añade pruebas para cada regla nueva o modificada.
3. Comprueba que `dotnet build -c Release` y `dotnet test -c Release` terminen sin errores.
4. Abre un *pull request* e indica en qué hardware lo probaste, sin incluir identificadores.

Toda contribución debe cumplir estas reglas:

- Una lectura fallida nunca puede salir en OK.
- Los datos de prueba no pueden contener identificadores reales ni datos personales.
- No se aceptan drivers de la lista de bloqueo de Microsoft ni comandos enviados desde la app al hardware.

## Licencia

Atalaya se distribuye bajo la [licencia MIT](LICENSE).

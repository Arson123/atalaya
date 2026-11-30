# Atalaya

Atalaya vigilará la salud del hardware de un computador de forma continua y en solo lectura. Explicará cada alerta y **nunca dará por sano un dato que no pudo leer**.

> **⚠️ En desarrollo.** Atalaya **todavía no se puede instalar ni vigila el equipo**. Por ahora, el repositorio contiene la base común (reglas, umbrales, historial, alertas y registro), las reglas para discos, RAM, CPU, GPU NVIDIA, batería y red, y sus pruebas. También incluye los lectores de RAM, GPU NVIDIA, batería, red y eventos de Windows, además del código para ejecutar `smartctl`. Los lectores se han probado en un PC con Windows 11, dos SSD SATA y una GPU NVIDIA; uno de los SSD estaba en reposo en la prueba del lector final. Faltan por probar con hardware real NVMe, HDD, batería y RAM ECC. Todavía no hay un servicio ni una app que los usen. Salvo que se indique lo contrario, este README describe el diseño previsto.

## Contenido

- [Estado del proyecto](#estado-del-proyecto)
- [Qué vigilará](#qué-vigilará)
- [Estados y cobertura](#estados-y-cobertura)
- [Cómo se evaluará la RAM](#cómo-se-evaluará-la-ram)
- [Arquitectura prevista](#arquitectura-prevista)
- [Compilar y probar](#compilar-y-probar)
- [Instalación y uso](#instalación-y-uso)
- [Configuración](#configuración)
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
| Windows 11 | En desarrollo, aún no disponible |
| Linux | Pendiente |
| macOS | Pendiente; la telemetría será más limitada |
| Servidores con BMC | Pendiente |
| Máquinas virtuales | Sin vigilancia del hardware; saldrán en Unknown |

## Qué vigilará

Esto es lo previsto para la primera versión, en Windows:

| Componente | Datos principales |
|---|---|
| Discos ATA y NVMe | Errores, desgaste, reserva, temperatura y resultados de autotests |
| CPU | Errores de hardware registrados por Windows (WHEA) |
| RAM | Módulos, ECC si está disponible, pantallazos azules y resultados del diagnóstico de memoria de Windows |
| GPU NVIDIA | Temperatura, potencia, errores ECC, estado de la memoria y motivos de reducción de velocidad |
| Batería | Capacidad actual frente a la de diseño y ciclos |
| Red | Enlace, velocidad, dúplex y errores |
| Sensores de la placa | Sin lector en la primera versión; saldrán en Unknown |

La primera versión **no incluirá pruebas activas** ni instalará drivers.

## Estados y cobertura

| Código | Estado | Significado |
|---:|---|---|
| 0 | **OK** | Los datos que determinan el estado se leyeron y están dentro de los límites |
| 1 | **Warning** | Hay una señal que conviene revisar |
| 2 | **Critical** | Hay una señal grave que requiere atención |
| 3 | **Unknown** | No hay datos suficientes o fiables para evaluar el estado |

Para calcular el estado de cada componente y del equipo, el orden será **Critical > Warning > Unknown > OK**. Los códigos no indican esa prioridad. Cada Warning o Critical mostrará la métrica, el valor, el umbral y la fuente.

La **cobertura** indicará cuántos datos se leyeron de todos los esperados. Siempre aparecerá junto al estado.

### Cuándo un Unknown no cambia el estado general

Hay dos excepciones. Ambas serán visibles y bajarán la cobertura:

1. **Dato no soportado:** se confirmó que el hardware o el sistema no lo ofrece, como los avisos de errores en tiempo real en una RAM sin ECC.
2. **Sin lector:** Atalaya todavía no puede leer ese dato, como los ventiladores en Windows.

Los errores de lectura, la falta de permisos, los tiempos agotados y la falta de `smartctl` **sí cambiarán el estado**. Ni un componente ni el equipo saldrán en OK sin datos válidos. Estas excepciones no se aplicarán a las máquinas virtuales.

## Cómo se evaluará la RAM

La RAM sin ECC no avisa al sistema de sus errores en tiempo real. Para evaluar también estos equipos, Atalaya combinará los datos de los módulos, las señales de Windows y el resultado de su diagnóstico de memoria.

| Estado | Condición |
|---|---|
| **Critical** | El último diagnóstico que dio un resultado encontró errores, o un error grave de hardware (WHEA 18) se asignó a la RAM |
| **Warning** | Falta memoria, hay 2 o más pantallazos en 90 días sin una prueba limpia posterior al último, o hay una ráfaga de errores corregidos (WHEA 47) |
| **OK** | Hay una prueba limpia de los últimos 90 días y ninguna otra señal de problema |
| **Unknown** | No hay ninguna prueba o la última prueba limpia ya venció |

Los plazos y límites se podrán configurar.

- Un pantallazo azul **no demuestra** que falle la RAM; también puede causarlo un controlador.
- Una prueba limpia **no garantiza** que la RAM esté sana.
- El *on-die ECC* de DDR5 no equivale a una memoria ECC completa.
- Atalaya podrá recomendar el diagnóstico de memoria de Windows, pero **no lo iniciará**. Esa prueba reinicia el equipo, así que guarda tu trabajo antes de usarla.

## Arquitectura prevista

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

- Si un lector se bloquea o falla, los demás seguirán funcionando.
- Si el servicio no responde o los datos son antiguos, la app mostrará Unknown, nunca el último OK.
- La base común no dependerá de Windows. Cada sistema tendrá sus propios lectores.

Tecnologías: C#, .NET 10 LTS y Avalonia 12. Los datos SMART se leerán con [smartmontools](https://www.smartmontools.org/), que se instalará aparte y no se distribuirá con Atalaya.

## Compilar y probar

Estos pasos permiten compilar y probar la base actual. **No instalan Atalaya.**

Necesitas:

- [Git](https://git-scm.com/)
- Windows 11 (por ahora, la solución completa solo se ha compilado y probado en Windows)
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

Por ahora no hace falta ser administrador ni instalar smartmontools.

## Instalación y uso

**Aún no disponibles.** Las instrucciones para instalar, usar, actualizar y desinstalar Atalaya se publicarán cuando se hayan probado en un equipo real.

## Configuración

Los valores predeterminados están en [`config/atalaya.json`](config/atalaya.json). El código ya puede leer y validar este archivo, pero **todavía no hay un servicio que lo use**.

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

La configuración puede ser más estricta que los límites del fabricante, **pero no más permisiva**. Si falta un campo, no se reconoce, está repetido o tiene un valor no válido, se rechaza todo el archivo y se indica el motivo.

## Seguridad y privacidad

El diseño sigue estas reglas:

- **Solo lectura:** la app no podrá enviar comandos al servicio ni al hardware.
- **Permisos mínimos:** la app y el servicio principal funcionarán sin permisos de administrador. En las pruebas con dos SSD SATA en Windows, `smartctl` solo leyó todos los datos como administrador. Por eso, un lector pequeño y separado usará una cuenta dedicada del grupo Administradores. Solo ejecutará `smartctl` con comandos fijos.
- **Sin puertos abiertos:** la primera versión usará un canal local protegido con los permisos de Windows.
- **Sin drivers propios ni de terceros:** WinRing0 está prohibido.
- **Datos locales:** la primera versión no enviará datos a otros equipos. El historial y los registros incluirán identificadores de hardware, como números de serie, pero no datos personales, contenido de archivos ni volcados de memoria.

Antes de compartir registros o resultados de `smartctl`, **borra los números de serie, WWN, UUID, direcciones MAC y nombres de usuario**.

## Limitaciones

Atalaya puede reducir las sorpresas, pero **no puede predecir todas las fallas**. OK no es una garantía: haz copias de seguridad y usa redundancia cuando sea necesario.

- **SMART:** es una señal estadística. Según estudios de [Google](https://www.usenix.org/legacy/events/fast07/tech/full_papers/pinheiro/pinheiro_html/index.html) y [Backblaze](https://www.backblaze.com/blog/what-smart-stats-indicate-hard-drive-failures/), una parte importante de las fallas de disco ocurre sin aviso previo: entre el 23 % y más del 50 %, según el estudio.
- **Atributos SMART 187 y 188:** los reportan casi solo los discos Seagate.
- **`percentage_used` en NVMe:** es una estimación del fabricante. Superar el 100 % no implica una falla inminente.
- **macOS:** lo previsto se basa en herramientas de la comunidad, no en documentación de Apple.

Además, en la primera versión para Windows:

- No se mostrará la temperatura de la CPU ni se avisará si reduce su velocidad por calor (*throttling*).
- No se leerán los ventiladores, los voltajes ni las temperaturas de la placa.
- Solo habrá lector para las GPU NVIDIA.

## Solución de problemas

| Problema | Qué hacer |
|---|---|
| `dotnet` no se reconoce | Instala el SDK de .NET 10 y abre una terminal nueva |
| `dotnet --list-sdks` no muestra una versión 10 | Instala el **SDK**, no solo el *runtime* |
| Windows muestra el error `0x800711C7` | Una directiva de control de aplicaciones, como Smart App Control, bloqueó un archivo. Los archivos de Atalaya aún no están firmados. Consulta con quien administra el equipo y **no desactives la protección solo para probar Atalaya** |

Cuando se pueda instalar Atalaya, se añadirá ayuda para el servicio, la app y los lectores.

## Próximas etapas

1. Base común y Windows (**en curso**)
2. Linux
3. macOS
4. Servidores con BMC y consola central
5. Pruebas activas, siempre con autorización y posibilidad de cancelarlas

## Contribuir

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

namespace Atalaya.App;

/// <summary>
/// Título claro de cada dato, para cualquier persona. El nombre técnico sigue en el detalle técnico; una métrica sin
/// título nunca se oculta: se muestra con su nombre técnico.
/// </summary>
public static class MetricText
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        // Discos SATA (SMART)
        ["ata.5.raw"] = "Sectores reasignados",
        ["ata.187.growth"] = "Errores que el disco no pudo corregir",
        ["ata.188.growth"] = "Órdenes que tardaron demasiado",
        ["ata.197.raw"] = "Sectores pendientes de reasignar",
        ["ata.197.growth"] = "Aumento de sectores pendientes",
        ["ata.198.growth"] = "Sectores que no se pudieron leer",
        ["ata.199.growth"] = "Errores de cable o conector",
        ["ata.selftest.failed"] = "Autotest del disco con errores",
        ["smart.failed"] = "Autoevaluación SMART",

        // Discos NVMe
        ["nvme.available_spare"] = "Reserva disponible",
        ["nvme.critical_warning"] = "Aviso crítico del disco",
        ["nvme.error_log_entries"] = "Entradas del registro de errores",
        ["nvme.media_errors"] = "Errores de datos",
        ["nvme.media_errors.growth"] = "Aumento de errores de datos",
        ["nvme.percentage_used"] = "Desgaste estimado",
        ["nvme.selftest.failed"] = "Autotest del disco con errores",
        ["nvme.unsafe_shutdowns"] = "Apagados sin cerrar bien",

        // Discos en general
        ["disk.connected"] = "Disco conectado",
        ["disk.read"] = "Lectura de los discos",
        ["disk.temperature"] = "Temperatura del disco",
        ["disk.windows_health"] = "Estado según Windows",
        ["raid.read"] = "Lectura de los volúmenes RAID",
        ["raid.volume"] = "Volumen RAID",

        // CPU
        ["cpu.temperature"] = "Temperatura de la CPU",
        ["cpu.temperature.read"] = "Lectura de la temperatura de la CPU",
        ["cpu.control"] = "Valor de control térmico de la CPU",
        ["cpu.unidentified"] = "Sensor de CPU sin identificar",
        ["cpu.throttling"] = "CPU frenada por calor",
        ["cpu.throttling.count_1h"] = "Veces que la CPU se frenó por calor",
        ["cpu.firmware_limit.count_1h"] = "Velocidad de la CPU limitada por el firmware",
        ["cpu.mce.corrected_1h"] = "Errores de hardware corregidos",
        ["cpu.mce.uncorrected"] = "Errores de hardware no corregidos",
        ["cpu.mce.unreadable"] = "Errores de hardware sin interpretar",
        ["cpu.mce.read"] = "Lectura de los errores de hardware",
        ["whea.17.count"] = "Errores de hardware corregidos (registro)",
        ["whea.18.count"] = "Errores graves de hardware",
        ["whea.19.count_1h"] = "Errores de hardware corregidos",
        ["events.subscription"] = "Aviso inmediato de errores de hardware",

        // RAM
        ["memory.crashes"] = "Pantallazos recientes",
        ["memory.test.failed"] = "Prueba de memoria",
        ["memory.test.age_days"] = "Días desde la última prueba de memoria",
        ["memory.missing_modules"] = "Módulos de RAM que faltan",
        ["memory.missing_gb"] = "Memoria que falta",
        ["memory.ecc_errors"] = "Detección de errores de RAM (ECC)",
        ["memory.edac.read"] = "Lectura de los errores de RAM",
        ["memory.ue"] = "Errores de RAM no corregidos",
        ["memory.ue.new"] = "Errores de RAM no corregidos nuevos",
        ["memory.ce_24h"] = "Errores de RAM corregidos en 24 horas",
        ["memory.ce.new"] = "Errores de RAM corregidos nuevos",
        ["whea.47.count_1h"] = "Errores de RAM corregidos",

        // GPU
        ["gpu.read"] = "Lectura de la GPU",
        ["gpu.health"] = "Estado de la GPU",
        ["gpu.temperature"] = "Temperatura de la GPU",
        ["gpu.power_watts"] = "Consumo de la GPU",
        ["gpu.clock_reasons"] = "Motivos por los que la GPU va más lenta",
        ["gpu.ecc.dbe"] = "Errores de memoria de la GPU no corregidos",
        ["gpu.ecc.sbe"] = "Errores de memoria de la GPU corregidos",
        ["gpu.ecc.sbe.growth"] = "Aumento de errores de memoria corregidos",
        ["gpu.retired_pages"] = "Páginas de memoria retiradas",
        ["gpu.retired_pages.growth"] = "Aumento de páginas retiradas",
        ["gpu.remapped_rows"] = "Filas de memoria sustituidas",
        ["gpu.remapped_rows.growth"] = "Aumento de filas sustituidas",
        ["gpu.remap_pending"] = "Sustitución de memoria pendiente",
        ["gpu.remap_failed"] = "Sustitución de memoria fallida",

        // Batería
        ["battery.read"] = "Lectura de la batería",
        ["battery.health_percent"] = "Salud de la batería",
        ["battery.cycles"] = "Ciclos de carga",

        // Red
        ["network.read"] = "Lectura de la red",
        ["network.connected"] = "Cable conectado",
        ["network.link_mbps"] = "Velocidad de conexión",
        ["network.max_mbps"] = "Velocidad máxima vista",
        ["network.speed_deficit_mbps"] = "Velocidad por debajo de la esperada",
        ["network.full_duplex"] = "Envío y recepción a la vez",
        ["network.crc"] = "Errores de transmisión",
        ["network.crc.growth"] = "Aumento de errores de transmisión",
        ["network.receive_errors"] = "Errores al recibir",
        ["network.send_errors"] = "Errores al enviar",
        ["network.receive_discards"] = "Paquetes descartados al recibir",
        ["network.send_discards"] = "Paquetes descartados al enviar",

        // Sensores
        ["sensors.read"] = "Lectura de los sensores",
        ["sensors.fans"] = "Ventiladores",
        ["sensors.voltages"] = "Voltajes",
        ["sensors.board_temperature"] = "Temperatura de la placa",

        // BMC
        ["bmc.read"] = "Lectura del BMC",
        ["bmc.log.critical_count"] = "Eventos graves en el registro del BMC",
        ["bmc.log.future_entries"] = "Eventos del BMC con fecha futura",
        ["bmc.log.reviewed_entries"] = "Eventos del BMC revisados",

        // Equipo
        ["machine.type"] = "Tipo de equipo",
    };

    // Métricas que llevan el nombre del sensor, módulo o recurso al final.
    private static readonly (string Prefix, string Title)[] Prefixes =
    [
        ("cpu.temperature.", "Temperatura de la CPU"),
        ("cpu.control.", "Valor de control térmico de la CPU"),
        ("cpu.unidentified.", "Sensor de CPU sin identificar"),
        ("memory.ue.", "Errores de RAM no corregidos"),
        ("memory.ce_24h.", "Errores de RAM corregidos en 24 horas"),
        ("sensors.temperature.", "Temperatura"),
        ("sensors.fan.", "Ventilador"),
        ("sensors.voltage.", "Voltaje"),
        ("bmc.system.", "Estado del sistema según el BMC"),
        ("bmc.chassis.", "Estado del chasis según el BMC"),
        ("bmc.processor.", "Estado del procesador según el BMC"),
        ("bmc.memory.", "Estado de la memoria según el BMC"),
        ("bmc.drive.", "Estado del disco según el BMC"),
        ("bmc.powersupply.", "Estado de la fuente de alimentación según el BMC"),
        ("bmc.fan.", "Estado del ventilador según el BMC"),
        ("bmc.sensor.", "Sensor del BMC"),
    ];

    public static string Title(string metric)
    {
        if (Titles.TryGetValue(metric, out var title))
            return title;

        foreach (var (prefix, text) in Prefixes)
        {
            if (metric.StartsWith(prefix, StringComparison.Ordinal) && metric.Length > prefix.Length)
            {
                var name = metric[prefix.Length..];
                // En los sensores de Linux va antes el chip: solo se muestra la etiqueta.
                if (prefix.StartsWith("sensors.", StringComparison.Ordinal) && name.IndexOf('.') is var dot and >= 0)
                    name = name[(dot + 1)..];
                return $"{text}: {name}";
            }
        }

        return metric;
    }
}

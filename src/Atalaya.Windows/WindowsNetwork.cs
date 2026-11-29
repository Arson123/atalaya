using Atalaya.Core;

namespace Atalaya.Windows;

public static class WindowsNetwork
{
    private const string Scope = @"root\StandardCimv2";

    /// <summary>Lee los adaptadores físicos. Devuelve null si falla la consulta principal.</summary>
    public static IReadOnlyList<NetworkAdapterInput>? Read()
    {
        var statistics = Wmi.Query(
            "SELECT InstanceID, ReceivedPacketErrors, OutboundPacketErrors, ReceivedDiscardedPackets, "
            + "OutboundDiscardedPackets FROM MSFT_NetAdapterStatisticsSettingData",
            s => (
                Id: s["InstanceID"] as string,
                ReceiveErrors: Wmi.Number(s["ReceivedPacketErrors"]),
                SendErrors: Wmi.Number(s["OutboundPacketErrors"]),
                ReceiveDiscards: Wmi.Number(s["ReceivedDiscardedPackets"]),
                SendDiscards: Wmi.Number(s["OutboundDiscardedPackets"])),
            Scope);

        return Wmi.Query(
            "SELECT InterfaceGuid, NdisPhysicalMedium, MediaConnectState, InterfaceAdminStatus, ReceiveLinkSpeed, "
            + "TransmitLinkSpeed, FullDuplex FROM MSFT_NetAdapter WHERE ConnectorPresent = TRUE AND Virtual = FALSE",
            a =>
            {
                var id = a["InterfaceGuid"] as string;
                var stats = statistics?.FirstOrDefault(
                    s => id is not null && string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

                return new NetworkAdapterInput(
                    id,
                    IsEthernet: Wmi.Number(a["NdisPhysicalMedium"]) == 14,
                    Connected: IsConnected(Wmi.Number(a["InterfaceAdminStatus"]), Wmi.Number(a["MediaConnectState"])),
                    LinkMbps: ToMbps(Wmi.Number(a["ReceiveLinkSpeed"]), Wmi.Number(a["TransmitLinkSpeed"])),
                    FullDuplex: a["FullDuplex"] as bool?,
                    stats?.ReceiveErrors,
                    stats?.SendErrors,
                    stats?.ReceiveDiscards,
                    stats?.SendDiscards,
                    // Windows no ofrece un contador CRC separado en esta fuente.
                    CrcErrors: null);
            },
            Scope);
    }

    // Un adaptador desactivado por el usuario (2) se trata como desconectado.
    private static bool? IsConnected(decimal? adminStatus, decimal? mediaState) => (adminStatus, mediaState) switch
    {
        (2, _) or (_, 2) => false,
        (_, 1) => true,
        _ => null,
    };

    private static decimal? ToMbps(decimal? receive, decimal? send)
    {
        // Windows usa el máximo de 64 bits si no conoce la velocidad; más de 1 Tbps no es creíble.
        const decimal maxBitsPerSecond = 1_000_000_000_000;
        return receive is { } r && send is { } s && Math.Max(r, s) <= maxBitsPerSecond
            ? Math.Min(r, s) / 1_000_000
            : null;
    }
}

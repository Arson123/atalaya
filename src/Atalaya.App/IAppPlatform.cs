using Atalaya.Core;

namespace Atalaya.App;

/// <summary>Lo que cambia en la app entre Windows y Linux: leer el estado, mostrar avisos y saber cuándo abrir la ventana.</summary>
internal interface IAppPlatform : IDisposable
{
    /// <summary>Devuelve null si no hay datos válidos del servicio.</summary>
    Task<MachineSnapshot?> ReadSnapshotAsync();

    /// <summary>Devuelve false si no se pudo mostrar el aviso.</summary>
    bool ShowNotification(string title, string text, bool isCritical);

    /// <summary>Quita el aviso, si el sistema lo necesita.</summary>
    void HideNotification();

    /// <summary>Llama a <paramref name="show"/> cuando otra copia de la app pide mostrar la ventana.</summary>
    void OnShowRequest(Action show);
}

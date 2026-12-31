using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

internal static class CambioDeTrafico
{
    /// <summary>
    /// Como <see cref="IProxy.CambiarAsync"/>, pero no da por fallido un cambio que se aplicó aunque se perdiera la
    /// respuesta.
    /// </summary>
    public static async Task CambiarConfirmandoAsync(this IProxy proxy, Aplicacion app, Color color, CancellationToken ct)
    {
        try
        {
            await proxy.CambiarAsync(app, color, ct);
        }
        catch (OperacionException) when (!ct.IsCancellationRequested)
        {
            if (await proxy.ActivoAsync(app, ct) != color)
                throw;
        }
    }
}

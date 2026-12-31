using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>
/// Despliegue blue-green. Hasta el cambio de tráfico, cualquier fallo se resuelve borrando la versión nueva: la actual no se toca.
/// Durante el drenaje, si la nueva deja de estar sana, el tráfico vuelve a la anterior.
/// </summary>
public class Desplegar(
    FaseDescarte descarte,
    FaseImagen imagen,
    FaseProduccion produccion,
    Seguimiento seguimiento,
    IProxy proxy,
    IContenedores contenedores,
    ILogger<Desplegar> log
)
{
    /// <summary>Si se cancela (el servicio se apaga), queda sin terminar y <see cref="Recuperar"/> lo retoma.</summary>
    public async Task EjecutarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        await IntentarAsync(seguimiento.Empezar(app, despliegue), ct);
        if (despliegue.Estado == Estado.Cancelado)
            return; // No ha construido nada.
        try
        {
            await contenedores.LimpiarCacheAsync(ct);
        }
        catch (OperacionException ex)
        {
            log.LogWarning("No se ha podido limpiar la caché de build: {Error}", ex.Message);
        }
    }

    private async Task IntentarAsync(DespliegueEnCurso curso, CancellationToken ct)
    {
        Color? arrancado = null; // Con valor desde que puede existir su contenedor.
        try
        {
            var actual = await proxy.ActivoAsync(curso.App, ct);
            if (await DescartarAsync(curso, actual, ct))
                return;

            curso.Avanzar(Estado.Construyendo);
            await curso.PublicarAsync(ct);
            await imagen.ConstruirAsync(curso, ct);
            var completa = await imagen.CompletarVariablesAsync(curso, ct);
            await imagen.MigrarAsync(curso, completa, ct);

            var nuevo = actual?.Otro() ?? Color.Blue;
            curso.Avanzar(Estado.Arrancando, nuevo);
            arrancado = nuevo;
            await produccion.ArrancarAsync(curso, completa, nuevo, ct);
            await produccion.CambiarTraficoAsync(curso, nuevo, ct);
            await produccion.CerrarAsync(curso, nuevo, actual, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var esperable = ex is OperacionException or DominioException;
            if (!esperable)
                log.LogError(ex, "{App}: error inesperado en el despliegue {Id}", curso.App.Nombre, curso.Id);
            if (arrancado is { } color)
                await produccion.DescartarAsync(curso, color, ct);
            await curso.TerminarYComunicarAsync(Estado.Fallido, esperable ? ex.Message : "Error inesperado. Mira el log del servicio.", ct);
        }
    }

    /// <returns>True si el commit no hace falta y el despliegue ya ha terminado.</returns>
    private async Task<bool> DescartarAsync(DespliegueEnCurso curso, Color? actual, CancellationToken ct)
    {
        if (await descarte.MotivoAsync(curso, actual, ct) is { } motivo)
        {
            curso.Terminar(Estado.Cancelado, motivo);
            return true;
        }
        if (!curso.App.GitHub.EsperarTests || !curso.PorPush)
            return false;

        curso.Avanzar(Estado.EsperandoTests);
        await curso.PublicarAsync(ct);
        if (await descarte.EsperarTestsAsync(curso, ct) is not { } abandono)
            return false;
        curso.Terminar(Estado.Cancelado, abandono);
        await curso.PublicarAsync(ct); // Si no, el commit se quedaría pendiente para siempre.
        return true;
    }
}

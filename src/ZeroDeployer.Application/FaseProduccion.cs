using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Tercera fase: arranca la versión nueva, le pasa el tráfico y retira la que sobre, que puede ser la propia nueva.</summary>
public class FaseProduccion(IContenedores contenedores, IProxy proxy, ISondaSalud sonda, TimeProvider reloj, ILogger<Desplegar> log)
{
    private const int FallosParaRevertir = 3;

    /// <summary>La versión nueva ya puede atender, pero aún no recibe tráfico.</summary>
    /// <param name="completa">Con todas las variables que recibe el contenedor.</param>
    public async Task ArrancarAsync(DespliegueEnCurso curso, Aplicacion completa, Color nuevo, CancellationToken ct)
    {
        await contenedores.ArrancarAsync(completa, nuevo, curso.Sha, ct);
        curso.Avanzar(Estado.Verificando);
        await VerificarAsync(curso, nuevo, ct);
        await contenedores.ConsolidarAsync(curso.App, nuevo, ct);
    }

    public async Task CambiarTraficoAsync(DespliegueEnCurso curso, Color nuevo, CancellationToken ct)
    {
        curso.Avanzar(Estado.CambiandoTrafico);
        await proxy.CambiarConfirmandoAsync(curso.App, nuevo, ct);
    }

    /// <summary>
    /// Retira la versión anterior o, si la nueva enferma, vuelve a ella. La nueva ya está en producción: nada de lo que pase aquí
    /// cuenta como fallo ni la borra, salvo que la anterior vuelva a atender.
    /// </summary>
    public async Task CerrarAsync(DespliegueEnCurso curso, Color nuevo, Color? anterior, CancellationToken ct)
    {
        curso.Avanzar(Estado.Drenando);
        try
        {
            if (anterior is { } antiguo && await DrenarAsync(curso, nuevo, antiguo, ct))
                return;
            await contenedores.LimpiarImagenesAsync(curso.App, curso.Sha, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{App}: no se ha podido cerrar el despliegue", curso.App.Nombre);
            curso.Pega = curso.Pega is null ? "No se ha podido limpiar la versión antigua: " + ex.Message : $"{curso.Pega} {ex.Message}";
        }
        await curso.TerminarYComunicarAsync(Estado.Completado, curso.Pega, ct);
    }

    /// <summary>Borra la versión nueva, salvo que esté atendiendo. No lanza excepciones.</summary>
    public async Task DescartarAsync(DespliegueEnCurso curso, Color nuevo, CancellationToken ct)
    {
        var app = curso.App;
        try
        {
            // El cambio de tráfico pudo aplicarse aunque diera error (respuesta perdida). Ante la duda no se borra nada.
            if (await proxy.ActivoAsync(app, ct) == nuevo)
            {
                curso.Anotar($"{nuevo} está recibiendo tráfico: no se borra.");
                return;
            }
            curso.Anotar($"-- Logs de {nuevo}\n{await contenedores.LogsAsync(app, nuevo, ct)}\n--");
            await contenedores.RetirarAsync(app, nuevo, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{App}: no se ha podido descartar {Color}", app.Nombre, nuevo);
            curso.Anotar($"No se ha podido borrar {nuevo}: {ex.Message}");
        }
    }

    /// <returns>True si se ha vuelto a la anterior y el despliegue ya ha terminado.</returns>
    private async Task<bool> DrenarAsync(DespliegueEnCurso curso, Color nuevo, Color antiguo, CancellationToken ct)
    {
        curso.Anotar($"Esperando {curso.App.Plazos.DrenajeSegundos} s a que {antiguo} termine sus peticiones.");
        // Con la nueva enferma, la anterior se conserva: puede hacer falta para arreglarlo a mano.
        if (await ObservarAsync(curso, nuevo, ct) is { } fallo)
            return await RevertirAsync(curso, nuevo, antiguo, fallo, ct);
        await contenedores.RetirarAsync(curso.App, antiguo, ct);
        return false;
    }

    /// <returns>False si no ha sido posible: la nueva sigue atendiendo y <see cref="DespliegueEnCurso.Pega"/> dice por qué.</returns>
    private async Task<bool> RevertirAsync(DespliegueEnCurso curso, Color nuevo, Color antiguo, string fallo, CancellationToken ct)
    {
        var app = curso.App;
        curso.Pega = $"La versión nueva ha dejado de estar sana con tráfico real: {fallo}.";
        if (await sonda.ProbarAsync(app, antiguo, ct) is { } tampoco)
        {
            curso.Pega += $" No se ha vuelto atrás porque la anterior tampoco lo está: {tampoco}.";
            return false;
        }
        curso.Avanzar(Estado.Revirtiendo);
        try
        {
            await proxy.CambiarConfirmandoAsync(app, antiguo, ct);
        }
        catch (OperacionException ex) when (!ct.IsCancellationRequested)
        {
            curso.Pega += " No se ha podido volver atrás: " + ex.Message;
        }
        if (await proxy.ActivoAsync(app, ct) != antiguo)
            return false;
        await DescartarAsync(curso, nuevo, ct);
        await curso.TerminarYComunicarAsync(Estado.Revertido, curso.Pega, ct);
        return true;
    }

    /// <summary>Vigila la versión nueva mientras dura el drenaje.</summary>
    /// <returns>Null si ha aguantado; si no, el último fallo. Uno suelto no cuenta, pero el drenaje no acaba con uno pendiente.</returns>
    private async Task<string?> ObservarAsync(DespliegueEnCurso curso, Color color, CancellationToken ct)
    {
        var app = curso.App;
        var inicio = reloj.GetTimestamp();
        var fallos = 0;
        while (fallos > 0 || reloj.GetElapsedTime(inicio).TotalSeconds < app.Plazos.DrenajeSegundos)
        {
            await Task.Delay(TimeSpan.FromSeconds(app.Salud.IntervaloSegundos), reloj, ct);
            var fallo = await sonda.ProbarAsync(app, color, ct);
            fallos = fallo is null ? 0 : fallos + 1;
            if (fallo is not null)
                curso.Anotar($"{app.Salud.Ruta}: {fallo} ({fallos} de {FallosParaRevertir})");
            if (fallos == FallosParaRevertir)
                return fallo;
        }
        return null;
    }

    private async Task VerificarAsync(DespliegueEnCurso curso, Color color, CancellationToken ct)
    {
        var app = curso.App;
        var inicio = reloj.GetTimestamp();
        while (true)
        {
            var fallo = await sonda.ProbarAsync(app, color, ct);
            curso.Anotar($"{app.Salud.Ruta}: {fallo ?? "200 OK"}");
            if (fallo is null)
                return;
            if (await contenedores.BuscarAsync(app, color, ct) is not { EnMarcha: true })
                throw new OperacionException("El contenedor nuevo se ha parado al arrancar.");
            if (reloj.GetElapsedTime(inicio).TotalSeconds + app.Salud.IntervaloSegundos > app.Salud.TimeoutSegundos)
                throw new OperacionException(
                    $"{app.Salud.Ruta} no ha respondido 200 en {app.Salud.TimeoutSegundos} s. Último intento: {fallo}"
                );
            await Task.Delay(TimeSpan.FromSeconds(app.Salud.IntervaloSegundos), reloj, ct);
        }
    }
}

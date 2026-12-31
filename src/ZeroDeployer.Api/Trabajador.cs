using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

/// <summary>Un bucle por aplicación: dentro de una los despliegues van de uno en uno; entre aplicaciones, en paralelo.</summary>
public class Trabajador(
    IReadOnlyList<Aplicacion> aplicaciones,
    Cola cola,
    Recuperar recuperar,
    Desplegar desplegar,
    Vigilar vigilar,
    IOptions<Opciones> opciones,
    TimeProvider reloj,
    ILogger<Trabajador> log
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await ReintentarAsync("preparar el proxy", () => recuperar.PrepararProxyAsync(ct), ct);
        await Task.WhenAll(aplicaciones.SelectMany(app => new[] { AtenderAsync(app, ct), VigilarAsync(app, ct) }));
    }

    private async Task VigilarAsync(Aplicacion app, CancellationToken ct)
    {
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(opciones.Value.VigilanciaSegundos), reloj, ct);
            try
            {
                await vigilar.ComprobarAsync(app, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "{App}: no se ha podido comprobar su salud", app.Nombre);
            }
        }
    }

    private async Task AtenderAsync(Aplicacion app, CancellationToken ct)
    {
        await ReintentarAsync($"recuperar {app.Nombre}", () => recuperar.EjecutarAsync(app, ct), ct);
        await foreach (var despliegue in cola.LeerAsync(app, ct))
        {
            try
            {
                await desplegar.EjecutarAsync(app, despliegue, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogError(ex, "{App}: el despliegue {Id} ha quedado a medias", app.Nombre, despliegue.Id);
            }
        }
    }

    // Tras reiniciar el servidor, Docker o el proxy pueden tardar un poco más que este servicio.
    private async Task ReintentarAsync(string que, Func<Task> accion, CancellationToken ct)
    {
        while (true)
        {
            try
            {
                await accion();
                return;
            }
            catch (OperacionException ex)
            {
                log.LogWarning("No se puede {Que}: {Error} Se reintenta en 5 s.", que, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}

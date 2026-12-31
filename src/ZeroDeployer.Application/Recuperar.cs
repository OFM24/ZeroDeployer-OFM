using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Al arrancar el servicio, deja cada aplicación atendida por una sola versión y retoma lo que quedó a medias.</summary>
public class Recuperar(
    IProxy proxy,
    IContenedores contenedores,
    ISondaSalud sonda,
    IRegistro registro,
    Seguimiento seguimiento,
    Cola cola,
    TimeProvider reloj,
    ILogger<Recuperar> log
)
{
    /// <summary>Lo que necesita el proxy antes de atender a ninguna aplicación.</summary>
    public Task PrepararProxyAsync(CancellationToken ct) => proxy.PrepararAsync(ct);

    /// <summary>
    /// Devuelve la ruta a una aplicación que la haya perdido, borra lo que dejó a medias un despliegue interrumpido y vuelve a
    /// encolar el que hay que repetir.
    /// </summary>
    /// <returns>El que se repite, o null si no hace falta o ya espera uno posterior.</returns>
    public async Task<Despliegue?> EjecutarAsync(Aplicacion app, CancellationToken ct)
    {
        var activo = await proxy.ActivoAsync(app, ct) ?? await DevolverRutaAsync(app, ct);
        var sinTerminar = registro.SinTerminar();
        var recienPedido = cola.EnEspera(app)?.Id; // Ha llegado después de arrancar: no se ha interrumpido.
        var interrumpidos = sinTerminar.Where(d => d.Aplicacion == app.Nombre && d.Id != recienPedido).OrderBy(d => d.Id).ToList();
        activo = await CompletarVueltaAtrasAsync(app, activo, interrumpidos, ct);
        // Si la activa no está sana, la otra puede ser la única que funciona. El siguiente despliegue la sustituirá.
        if (activo is { } atiende && await sonda.ProbarAsync(app, atiende, ct) is null)
            await contenedores.RetirarAsync(app, atiende.Otro(), ct);

        await CerrarAsync(app, activo, interrumpidos, ct);
        // Solo el último: los anteriores ya los había sustituido.
        return interrumpidos.LastOrDefault() is { Estado: Estado.Cancelado } ultimo ? cola.Repetir(app, ultimo.Sha, ultimo.Origen) : null;
    }

    /// <returns>El color que vuelve a atender, o null si no está claro cuál debe ser.</returns>
    private async Task<Color?> DevolverRutaAsync(Aplicacion app, CancellationToken ct)
    {
        var enMarcha = new List<Color>();
        foreach (var color in Enum.GetValues<Color>())
            if (await contenedores.BuscarAsync(app, color, ct) is { EnMarcha: true })
                enMarcha.Add(color);
        if (enMarcha is not [var unico] || await sonda.ProbarAsync(app, unico, ct) is not null)
            return null;
        log.LogWarning("{App}: el proxy no tenía su ruta; se restaura hacia {Color}", app.Nombre, unico);
        await proxy.CambiarAsync(app, unico, ct);
        return unico;
    }

    /// <summary>La vuelta atrás ya estaba decidida: si no llegó a aplicarse, se aplica ahora.</summary>
    /// <returns>El color que atiende al acabar.</returns>
    private async Task<Color?> CompletarVueltaAtrasAsync(
        Aplicacion app,
        Color? activo,
        IReadOnlyList<Despliegue> interrumpidos,
        CancellationToken ct
    )
    {
        if (activo is not { } malo || !interrumpidos.Any(d => d.Estado == Estado.Revirtiendo && d.Color == malo))
            return activo;
        var anterior = malo.Otro();
        if (await sonda.ProbarAsync(app, anterior, ct) is not null)
            return activo;
        await proxy.CambiarConfirmandoAsync(app, anterior, ct);
        return anterior;
    }

    private async Task CerrarAsync(Aplicacion app, Color? activo, IReadOnlyList<Despliegue> interrumpidos, CancellationToken ct)
    {
        var shaActivo = activo is { } color ? (await contenedores.BuscarAsync(app, color, ct))?.Sha : null;
        foreach (var despliegue in interrumpidos)
        {
            var enProduccion = despliegue.Color == activo && despliegue.Sha == shaActivo;
            despliegue.CerrarInterrumpido(enProduccion, "El servicio se reinició durante el despliegue.", reloj.GetUtcNow().UtcDateTime);
            registro.Guardar(despliegue);
            if (despliegue.Estado != Estado.Cancelado)
                await seguimiento.ComunicarAsync(app, despliegue, ct);
        }
    }
}

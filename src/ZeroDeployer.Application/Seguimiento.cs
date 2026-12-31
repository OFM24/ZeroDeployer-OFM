using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Deja constancia de cómo va cada despliegue: historial, log, avisos y estado en el commit.</summary>
public class Seguimiento(IRegistro registro, IAvisos avisos, IEstadoCommit estadoCommit, TimeProvider reloj, ILogger<Desplegar> log)
{
    public DespliegueEnCurso Empezar(Aplicacion app, Despliegue despliegue) => new(app, despliegue, this, registro, reloj, log);

    /// <summary>Muestra en el commit cómo va.</summary>
    public Task PublicarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct) =>
        estadoCommit.PublicarAsync(app, despliegue, ct);

    /// <summary>Cuenta cómo ha terminado.</summary>
    public async Task ComunicarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        await avisos.AvisarAsync(despliegue);
        await PublicarAsync(app, despliegue, ct);
    }
}

/// <summary>Un despliegue mientras se ejecuta. Cada paso queda guardado antes de darlo, para poder retomarlo tras una caída.</summary>
public sealed class DespliegueEnCurso(
    Aplicacion app,
    Despliegue despliegue,
    Seguimiento seguimiento,
    IRegistro registro,
    TimeProvider reloj,
    ILogger log
)
{
    public Aplicacion App => app;
    public CommitSha Sha => despliegue.Sha;
    public string Id => despliegue.Id;
    public bool PorPush => despliegue.Origen == Origen.Webhook;

    /// <summary>Lo que hay que contar aunque la versión nueva se quede en producción.</summary>
    public string? Pega { get; set; }

    public void Anotar(string linea) => registro.Anotar(Id, linea);

    public void AnotarSalida(string linea) => registro.AnotarSalida(Id, linea);

    public void Avanzar(Estado estado, Color? color = null)
    {
        despliegue.Avanzar(estado, color);
        registro.Guardar(despliegue);
        Anotar($"== {estado}");
        log.LogInformation("{App} {Sha}: {Estado}", app.Nombre, Sha.Corto, estado);
    }

    public void Terminar(Estado estado, string? motivo)
    {
        despliegue.Terminar(estado, motivo, reloj.GetUtcNow().UtcDateTime);
        registro.Guardar(despliegue);
        Anotar($"== {estado}{(motivo is null ? "" : ": " + motivo)}");
        log.LogInformation("{App} {Sha}: {Estado} {Motivo}", app.Nombre, Sha.Corto, estado, motivo);
    }

    public Task PublicarAsync(CancellationToken ct) => seguimiento.PublicarAsync(app, despliegue, ct);

    public async Task TerminarYComunicarAsync(Estado estado, string? motivo, CancellationToken ct)
    {
        Terminar(estado, motivo);
        await seguimiento.ComunicarAsync(app, despliegue, ct);
    }
}

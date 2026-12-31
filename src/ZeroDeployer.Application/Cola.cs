using System.Threading.Channels;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>
/// Un carril por aplicación con sitio para un solo despliegue en espera. Mientras uno está en marcha, el último commit en
/// llegar sustituye al que esperaba: desplegar los intermedios no aporta nada.
/// </summary>
public class Cola
{
    private readonly Dictionary<string, Channel<Despliegue>> _carriles;
    private readonly IRegistro _registro;
    private readonly TimeProvider _reloj;

    public Cola(IReadOnlyList<Aplicacion> aplicaciones, IRegistro registro, TimeProvider reloj)
    {
        (_registro, _reloj) = (registro, reloj);
        _carriles = aplicaciones.ToDictionary(
            a => a.Nombre,
            _ => Channel.CreateBounded<Despliegue>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest }, Sustituir)
        );
    }

    public Despliegue Encolar(Aplicacion app, CommitSha sha, Origen origen)
    {
        lock (_carriles[app.Nombre])
            return Poner(app, sha, origen);
    }

    /// <summary>Repite uno interrumpido, salvo que ya espere otro: es posterior, y ponerlo detrás lo sustituiría.</summary>
    public Despliegue? Repetir(Aplicacion app, CommitSha sha, Origen origen)
    {
        lock (_carriles[app.Nombre])
            return EnEspera(app) is null ? Poner(app, sha, origen) : null;
    }

    /// <summary>El que espera su turno, si hay alguno.</summary>
    public Despliegue? EnEspera(Aplicacion app) => _carriles[app.Nombre].Reader.TryPeek(out var despliegue) ? despliegue : null;

    private Despliegue Poner(Aplicacion app, CommitSha sha, Origen origen)
    {
        var despliegue = new Despliegue(app.Nombre, sha, origen, _reloj.GetUtcNow().UtcDateTime);
        _registro.Guardar(despliegue); // Antes de encolarlo: si el proceso se cae, se retoma al arrancar.
        _carriles[app.Nombre].Writer.TryWrite(despliegue);
        return despliegue;
    }

    /// <summary>Lo lee un único trabajador por aplicación: ese es el bloqueo que impide dos despliegues a la vez.</summary>
    public IAsyncEnumerable<Despliegue> LeerAsync(Aplicacion app, CancellationToken ct) => _carriles[app.Nombre].Reader.ReadAllAsync(ct);

    private void Sustituir(Despliegue despliegue)
    {
        despliegue.Terminar(Estado.Cancelado, "Sustituido por un commit posterior.", _reloj.GetUtcNow().UtcDateTime);
        _registro.Guardar(despliegue);
    }
}

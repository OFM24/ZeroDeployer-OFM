using System.Collections.Concurrent;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>
/// Comprueba la versión que atiende el tráfico y avisa cuando cae y cuando vuelve. No toca nada: de reiniciarla ya se ocupa
/// Docker.
/// </summary>
public class Vigilar(IProxy proxy, ISondaSalud sonda, IAvisos avisos)
{
    // Con uno solo, un cambio de color justo durante la comprobación parecería una caída.
    private const int FallosParaAvisar = 2;
    private readonly ConcurrentDictionary<string, int> _fallos = new();

    /// <summary>Una comprobación. Para cada aplicación se llama de una en una.</summary>
    public async Task ComprobarAsync(Aplicacion app, CancellationToken ct)
    {
        string? fallo;
        try
        {
            if (await proxy.ActivoAsync(app, ct) is not { } color)
                return; // Aún no se ha desplegado nunca.
            fallo = await sonda.ProbarAsync(app, color, ct);
        }
        catch (OperacionException ex)
        {
            fallo = ex.Message;
        }

        var antes = _fallos.GetValueOrDefault(app.Nombre);
        var ahora = _fallos[app.Nombre] = fallo is null ? 0 : Math.Min(antes + 1, FallosParaAvisar);
        if (antes < FallosParaAvisar && ahora == FallosParaAvisar)
            await avisos.AvisarSaludAsync(app, fallo);
        else if (antes == FallosParaAvisar && ahora == 0)
            await avisos.AvisarSaludAsync(app, null);
    }
}

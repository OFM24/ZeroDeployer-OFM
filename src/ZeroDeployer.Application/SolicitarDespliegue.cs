using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Pide despliegues, venga la petición de donde venga. Solo los encola: los ejecuta <see cref="Desplegar"/>.</summary>
public class SolicitarDespliegue(IReadOnlyList<Aplicacion> aplicaciones, Cola cola, IGit git)
{
    /// <summary>Uno por cada aplicación que siga esa rama; puede no haber ninguna.</summary>
    public IReadOnlyList<Despliegue> PorPush(string repositorio, string rama, CommitSha sha) =>
        aplicaciones
            .Where(a => a.Codigo.Repositorio.Equals(repositorio, StringComparison.OrdinalIgnoreCase) && a.Codigo.Rama == rama)
            .Select(a => cola.Encolar(a, sha, Origen.Webhook))
            .ToList();

    /// <param name="sha">Null: el último commit de la rama. Con uno anterior, vuelve atrás.</param>
    /// <returns>Null si la aplicación no existe.</returns>
    public async Task<Despliegue?> ManualAsync(string aplicacion, CommitSha? sha, CancellationToken ct) =>
        aplicaciones.SingleOrDefault(a => a.Nombre == aplicacion) is { } app
            ? cola.Encolar(app, sha ?? await git.PuntaAsync(app, ct), Origen.Manual)
            : null;
}

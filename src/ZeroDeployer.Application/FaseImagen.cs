using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Segunda fase: construye la imagen y migra la base de datos con ella. Producción no se toca.</summary>
public class FaseImagen(IGit git, IContenedores contenedores, IVariables variables, TurnosBuild turnos)
{
    public async Task ConstruirAsync(DespliegueEnCurso curso, CancellationToken ct)
    {
        var app = curso.App;
        if (await contenedores.ExisteImagenAsync(app, curso.Sha, ct))
        {
            curso.Anotar("La imagen ya existe: se reutiliza.");
            return;
        }
        using var turno = await turnos.OcuparAsync(() => curso.Anotar("Esperando a que terminen otros builds."), ct);
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromMinutes(app.Plazos.BuildMinutos));
        try
        {
            using var codigo = await git.DescargarAsync(app, curso.Sha, curso.AnotarSalida, limite.Token);
            await contenedores.ConstruirAsync(app, curso.Sha, codigo.Directorio, curso.AnotarSalida, limite.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OperacionException($"El build ha superado los {app.Plazos.BuildMinutos} minutos.");
        }
    }

    /// <returns>La aplicación con todas sus variables, para la migración y para el contenedor: los dos ven exactamente lo mismo.</returns>
    public async Task<Aplicacion> CompletarVariablesAsync(DespliegueEnCurso curso, CancellationToken ct)
    {
        var externas = await variables.ObtenerAsync(curso.App, ct);
        if (externas.Count > 0)
            curso.Anotar($"{externas.Count} variables leídas de AppConfig.");
        return curso.App.ConVariables(externas);
    }

    public async Task MigrarAsync(DespliegueEnCurso curso, Aplicacion completa, CancellationToken ct)
    {
        if (!completa.Migracion.Hay)
            return;
        if (!curso.PorPush && !await EsLaPuntaAsync(curso, ct))
        {
            curso.Anotar("Es un commit anterior: no se ejecuta la migración.");
            return;
        }
        curso.Avanzar(Estado.Migrando);
        await contenedores.MigrarAsync(completa, curso.Sha, curso.AnotarSalida, ct);
    }

    private async Task<bool> EsLaPuntaAsync(DespliegueEnCurso curso, CancellationToken ct)
    {
        try
        {
            return await git.PuntaAsync(curso.App, ct) == curso.Sha;
        }
        catch (OperacionException) when (!ct.IsCancellationRequested)
        {
            return false;
        } // Que GitHub no responda no debe impedir volver atrás.
    }
}

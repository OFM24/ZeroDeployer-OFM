using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Primera fase: decide si el commit de un push se tiene que desplegar. Lo pedido a mano pasa sin preguntas.</summary>
public class FaseDescarte(IGit git, ITests tests, IContenedores contenedores, TimeProvider reloj)
{
    /// <returns>Por qué no hay que desplegarlo; null si hay que seguir.</returns>
    public async Task<string?> MotivoAsync(DespliegueEnCurso curso, Color? actual, CancellationToken ct)
    {
        if (!curso.PorPush)
            return null;
        // Un webhook repetido o desordenado, aunque esté bien firmado, no debe devolver a producción un commit antiguo.
        var punta = await git.PuntaAsync(curso.App, ct);
        if (punta != curso.Sha)
            return LaRamaYaEstaEn(punta);
        return
            actual is { } color
            && await contenedores.BuscarAsync(curso.App, color, ct) is { EnMarcha: true } enUso
            && enUso.Sha == curso.Sha
            ? "Ese commit ya está desplegado."
            : null;
    }

    /// <returns>Null si han pasado; si la rama ha avanzado mientras tanto, por qué se abandona este commit.</returns>
    public async Task<string?> EsperarTestsAsync(DespliegueEnCurso curso, CancellationToken ct)
    {
        var app = curso.App;
        var inicio = reloj.GetTimestamp();
        ResultadoTests? anterior = null;
        while (true)
        {
            var resultado = await tests.ConsultarAsync(app, curso.Sha, ct);
            if (resultado != anterior)
                curso.Anotar($"Tests: {resultado.Estado} {resultado.Detalle}".TrimEnd());
            anterior = resultado;
            if (resultado.Estado == EstadoTests.Superados)
                return null;
            if (resultado.Estado == EstadoTests.Fallidos)
                throw new OperacionException($"Los tests no han pasado: {resultado.Detalle}.");
            if (reloj.GetElapsedTime(inicio).TotalMinutes >= app.GitHub.TestsTimeoutMinutos)
                throw new OperacionException(
                    resultado.Estado == EstadoTests.SinEmpezar
                        ? $"En {app.GitHub.TestsTimeoutMinutos} minutos no ha aparecido ningún test para este commit."
                        : $"Los tests no han terminado en {app.GitHub.TestsTimeoutMinutos} minutos: {resultado.Detalle}."
                );
            await Task.Delay(TimeSpan.FromSeconds(app.GitHub.TestsIntervaloSegundos), reloj, ct);
            try
            {
                var punta = await git.PuntaAsync(app, ct);
                if (punta != curso.Sha)
                    return LaRamaYaEstaEn(punta);
            }
            catch (OperacionException) when (!ct.IsCancellationRequested)
            {
                // Un corte pasajero: se vuelve a mirar en la siguiente vuelta.
            }
        }
    }

    private static string LaRamaYaEstaEn(CommitSha punta) => $"La rama ya está en {punta.Corto}.";
}

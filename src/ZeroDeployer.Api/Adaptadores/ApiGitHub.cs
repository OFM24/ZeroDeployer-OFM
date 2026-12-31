using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>
/// Lee los resultados de GitHub Actions y escribe el estado de los commits. El token necesita Actions: read y Commit
/// statuses: write.
/// </summary>
public class ApiGitHub(HttpClient http, ILogger<ApiGitHub> log) : ITests, IEstadoCommit
{
    private const int MaximoDescripcion = 140; // El de GitHub.

    public async Task<ResultadoTests> ConsultarAsync(Aplicacion app, CommitSha sha, CancellationToken ct)
    {
        HttpStatusCode estado;
        try
        {
            using var respuesta = await PedirAsync(
                app,
                HttpMethod.Get,
                $"actions/runs?head_sha={sha}&branch={Uri.EscapeDataString(app.Codigo.Rama)}&event=push&per_page=100",
                null,
                ct
            );
            if (respuesta.IsSuccessStatusCode)
                return Resumir((await respuesta.Content.ReadFromJsonAsync<Ejecuciones>(ct))?.Lista ?? []);
            estado = respuesta.StatusCode;
            var agotado =
                respuesta.Headers.Contains("Retry-After")
                || (respuesta.Headers.TryGetValues("X-RateLimit-Remaining", out var quedan) && quedan.First() == "0");
            if (estado is HttpStatusCode.Unauthorized or HttpStatusCode.NotFound || (estado == HttpStatusCode.Forbidden && !agotado))
                throw new OperacionException(
                    $"GitHub no deja leer los tests de {app.Codigo.Repositorio} ({(int)estado}). TokenGit necesita el permiso Actions: read."
                );
        }
        catch (Exception ex) when (EsPasajero(ex, ct))
        {
            return new(EstadoTests.EnMarcha, "GitHub no responde");
        }
        return new(EstadoTests.EnMarcha, $"GitHub ha respondido {(int)estado}");
    }

    public async Task PublicarAsync(Aplicacion app, Despliegue d, CancellationToken ct)
    {
        if (!app.GitHub.PublicarEstado)
            return;
        var (estado, texto) = d.Estado switch
        {
            Estado.Completado => ("success", d.Motivo ?? "En producción."),
            Estado.Fallido or Estado.Revertido => ("failure", d.Motivo ?? "Ha fallado."),
            Estado.Cancelado => ("error", d.Motivo ?? "Cancelado."),
            Estado.EsperandoTests => ("pending", "Esperando a los tests."),
            _ => ("pending", "Desplegando."),
        };
        if (texto.Length > MaximoDescripcion)
            texto = texto[..(MaximoDescripcion - 1)] + "…";
        try
        {
            using var respuesta = await PedirAsync(
                app,
                HttpMethod.Post,
                $"statuses/{d.Sha}",
                new
                {
                    state = estado,
                    description = texto,
                    context = "zerodeployer/" + app.Nombre,
                },
                ct
            );
            if (!respuesta.IsSuccessStatusCode)
                log.LogWarning(
                    "{App}: GitHub no ha aceptado el estado del commit ({Codigo}). TokenGit necesita el permiso Commit statuses: write",
                    app.Nombre,
                    (int)respuesta.StatusCode
                );
        }
        catch (Exception ex) when (EsPasajero(ex, ct))
        {
            log.LogWarning("{App}: no se ha podido publicar el estado del commit: {Error}", app.Nombre, ex.GetType().Name);
        }
    }

    private static ResultadoTests Resumir(IReadOnlyList<Ejecucion> ejecuciones)
    {
        if (ejecuciones.Count == 0)
            return new(EstadoTests.SinEmpezar);
        var fallidas = ejecuciones
            .Where(e => e.Status == "completed" && e.Conclusion is not ("success" or "neutral" or "skipped"))
            .ToList();
        if (fallidas.Count > 0)
            return new(EstadoTests.Fallidos, string.Join(", ", fallidas.Select(e => $"{e.Name} ({e.Conclusion})")));
        var pendientes = ejecuciones.Where(e => e.Status != "completed").ToList();
        return pendientes.Count > 0
            ? new(EstadoTests.EnMarcha, string.Join(", ", pendientes.Select(e => e.Name)))
            : new(EstadoTests.Superados);
    }

    private async Task<HttpResponseMessage> PedirAsync(Aplicacion app, HttpMethod metodo, string ruta, object? cuerpo, CancellationToken ct)
    {
        using var peticion = new HttpRequestMessage(metodo, $"repos/{app.Codigo.Repositorio}/{ruta}")
        {
            Content = cuerpo is null ? null : JsonContent.Create(cuerpo),
        };
        peticion.Headers.Authorization = new AuthenticationHeaderValue("Bearer", app.Codigo.Token);
        peticion.Headers.UserAgent.ParseAdd("ZeroDeployer"); // GitHub lo exige.
        peticion.Headers.Accept.ParseAdd("application/vnd.github+json");
        peticion.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return await http.SendAsync(peticion, ct);
    }

    private static bool EsPasajero(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

    private sealed record Ejecuciones([property: JsonPropertyName("workflow_runs")] IReadOnlyList<Ejecucion> Lista);

    private sealed record Ejecucion(string? Name, string Status, string? Conclusion);
}

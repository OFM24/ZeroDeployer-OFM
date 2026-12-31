using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

public static class Endpoints
{
    public static void MapearEndpoints(this WebApplication app)
    {
        app.MapGet("/health", () => "OK");
        app.MapPost("/webhooks/github", RecibirPushAsync);

        var api = app.MapGroup("/api").AddEndpointFilter(ExigirTokenAsync);
        api.MapGet("/aplicaciones", ListarAplicacionesAsync);
        api.MapPost("/aplicaciones/{nombre}/desplegar", DesplegarAsync);
        api.MapGet("/despliegues", ListarDespliegues);
        api.MapGet("/despliegues/{id}", ObtenerDespliegue);
        api.MapGet("/despliegues/{id}/log", LeerLog);
    }

    private static async ValueTask<object?> ExigirTokenAsync(EndpointFilterInvocationContext contexto, EndpointFilterDelegate siguiente)
    {
        var http = contexto.HttpContext;
        var esperado = "Bearer " + http.RequestServices.GetRequiredService<IOptions<Opciones>>().Value.TokenApi;
        // En tiempo constante y sobre el resumen: ni el contenido ni la longitud del token se pueden deducir de lo que tarda.
        return CryptographicOperations.FixedTimeEquals(Resumir(http.Request.Headers.Authorization.ToString()), Resumir(esperado))
            ? await siguiente(contexto)
            : Results.Problem("Falta el token o no es válido.", statusCode: StatusCodes.Status401Unauthorized);
    }

    private static byte[] Resumir(string texto) => SHA256.HashData(Encoding.UTF8.GetBytes(texto));

    private static async Task<IResult> RecibirPushAsync(HttpRequest peticion, WebhookGitHub webhook)
    {
        // La firma se calcula sobre los bytes exactos que ha enviado GitHub.
        using var cuerpo = new MemoryStream();
        await peticion.Body.CopyToAsync(cuerpo, peticion.HttpContext.RequestAborted);
        var recibido = webhook.Recibir(
            cuerpo.GetBuffer().AsSpan(0, (int)cuerpo.Length),
            peticion.Headers["X-Hub-Signature-256"],
            peticion.Headers["X-GitHub-Event"]
        );
        // GitHub espera la respuesta como mucho 10 segundos: se contesta ya y se despliega después.
        return recibido.Resultado switch
        {
            ResultadoWebhook.FirmaNoValida => Results.Problem(recibido.Mensaje, statusCode: StatusCodes.Status401Unauthorized),
            // GitHub crea los webhooks como formulario por defecto: con un error se ve en su panel que no funciona.
            ResultadoWebhook.ContenidoNoValido => Results.Problem(recibido.Mensaje, statusCode: StatusCodes.Status400BadRequest),
            ResultadoWebhook.Encolado => Responder(StatusCodes.Status202Accepted),
            _ => Responder(StatusCodes.Status200OK),
        };

        IResult Responder(int estado) =>
            Results.Json(new RespuestaPush(recibido.Mensaje, recibido.Despliegues.Select(d => d.Id).ToList()), statusCode: estado);
    }

    private static async Task<IEnumerable<RespuestaAplicacion>> ListarAplicacionesAsync(
        ConsultarAplicaciones consultar,
        IOptions<Opciones> opciones,
        CancellationToken ct
    )
    {
        var estados = await consultar.EjecutarAsync(ct);
        return estados.Select(e => RespuestaAplicacion.De(e, opciones.Value.Https));
    }

    /// <param name="sha">Null: la punta de la rama. Con uno anterior, vuelve atrás.</param>
    private static async Task<IResult> DesplegarAsync(string nombre, string? sha, SolicitarDespliegue solicitar, CancellationToken ct)
    {
        try
        {
            var despliegue = await solicitar.ManualAsync(nombre, sha is null ? null : CommitSha.Crear(sha), ct);
            return despliegue is null
                ? Results.NotFound()
                : Results.Json(RespuestaDespliegue.De(despliegue), statusCode: StatusCodes.Status202Accepted);
        }
        catch (Exception ex) when (ex is DominioException or OperacionException)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static IEnumerable<RespuestaDespliegue> ListarDespliegues(string? aplicacion, ConsultarDespliegues consultar) =>
        consultar.Listar(aplicacion).Select(RespuestaDespliegue.De);

    private static IResult ObtenerDespliegue(string id, ConsultarDespliegues consultar) =>
        consultar.Obtener(id) is { } despliegue ? Results.Ok(RespuestaDespliegue.De(despliegue)) : Results.NotFound();

    /// <param name="desde">Caracteres ya leídos: el panel sigue el log en directo y pide solo lo nuevo.</param>
    private static IResult LeerLog(string id, int? desde, ConsultarDespliegues consultar) =>
        consultar.LeerLog(id, desde ?? 0) is { } log ? Results.Text(log) : Results.NotFound();
}

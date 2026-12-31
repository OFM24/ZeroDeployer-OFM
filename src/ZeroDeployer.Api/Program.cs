using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using ZeroDeployer.Api;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(builder.Configuration["ZeroDeployer:FicheroAplicaciones"] ?? "/config/aplicaciones.json", optional: false);
Secretos.Resolver(builder.Configuration, "Aplicaciones", Environment.GetEnvironmentVariable);
var servicios = builder.Services;

var aplicaciones = (builder.Configuration.GetSection("Aplicaciones").Get<List<Aplicacion>>() ?? []).Select(a => a.Validar()).ToList();
if (aplicaciones.Count == 0) throw new DominioException("No hay ninguna aplicación en aplicaciones.json.");
foreach (var (que, repetidos) in new[]
{
    ("el nombre", aplicaciones.Select(a => a.Nombre)), ("el dominio", aplicaciones.SelectMany(a => a.Dominios.Select(d => d.ToLowerInvariant()))),
    ("el puerto", aplicaciones.SelectMany(a => new[] { a.PuertoBlue, a.PuertoGreen }).OfType<int>().Select(p => p.ToString()))
})
    if (repetidos.GroupBy(x => x).FirstOrDefault(g => g.Count() > 1) is { } grupo) throw new DominioException($"Dos aplicaciones comparten {que} '{grupo.Key}'.");

servicios.AddOptions<Opciones>().BindConfiguration("ZeroDeployer").ValidateDataAnnotations().ValidateOnStart();
servicios.AddSingleton<IReadOnlyList<Aplicacion>>(aplicaciones);
servicios.AddSingleton(TimeProvider.System);
servicios.AddSingleton<IRegistro, RegistroFicheros>();
servicios.AddSingleton<IGit, Git>();
servicios.AddSingleton<ApiGitHub>(s => new(new HttpClient { BaseAddress = new(s.GetRequiredService<IOptions<Opciones>>().Value.ApiGitHub), Timeout = TimeSpan.FromSeconds(10) }, s.GetRequiredService<ILogger<ApiGitHub>>()));
servicios.AddSingleton<ITests>(s => s.GetRequiredService<ApiGitHub>()).AddSingleton<IEstadoCommit>(s => s.GetRequiredService<ApiGitHub>());
servicios.AddSingleton<IVariables>(new AppConfig(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }));
servicios.AddSingleton<IContenedores, Docker>();
servicios.AddSingleton<IProxy, Caddy>();
servicios.AddSingleton<ISondaSalud>(new SondaHttp(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) }));
servicios.AddSingleton<IAvisos>(s => new Avisos(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, s.GetRequiredService<IOptions<Opciones>>(), s.GetRequiredService<ILogger<Avisos>>()));
servicios.AddSingleton<Cola>(s => new(aplicaciones, s.GetRequiredService<IRegistro>(), s.GetRequiredService<TimeProvider>()));
servicios.AddSingleton<TurnosBuild>(s => new(s.GetRequiredService<IOptions<Opciones>>().Value.BuildsSimultaneos));
servicios.AddSingleton<Seguimiento>();
servicios.AddSingleton<FaseDescarte>();
servicios.AddSingleton<FaseImagen>();
servicios.AddSingleton<FaseProduccion>();
servicios.AddSingleton<Desplegar>();
servicios.AddSingleton<Recuperar>();
servicios.AddSingleton<Vigilar>();
servicios.AddSingleton<SolicitarDespliegue>();
servicios.AddSingleton<ConsultarAplicaciones>();
servicios.AddSingleton<ConsultarDespliegues>();
servicios.AddSingleton(s => new WebhookGitHub(s.GetRequiredService<SolicitarDespliegue>(), s.GetRequiredService<IOptions<Opciones>>().Value.SecretoWebhook));
servicios.AddHostedService<Trabajador>();
servicios.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    o.SerializerOptions.Converters.Add(new CommitShaJson());
});
servicios.AddProblemDetails();
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 25 * 1024 * 1024; // El máximo que envía GitHub.
});

var app = builder.Build();
foreach (var a in aplicaciones.Where(a => a.AppConfigUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true))
    app.Logger.LogWarning("{Aplicacion}: AppConfigUrl es http, así que sus secretos viajan sin cifrar. Usa https.", a.Nombre);
app.UseExceptionHandler();
app.Use((http, siguiente) =>
{
    // Los logs que muestra el panel los escriben las aplicaciones: aunque uno colara HTML, no podría ejecutar nada.
    http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; font-src 'self'; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    http.Response.Headers.CacheControl = "no-cache"; // Tras actualizar, el navegador no se queda con el panel anterior.
    return siguiente(http);
});
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => "OK");
app.MapPost("/webhooks/github", async (HttpRequest peticion, WebhookGitHub webhook) =>
{
    // La firma se calcula sobre los bytes exactos que ha enviado GitHub.
    using var cuerpo = new MemoryStream();
    await peticion.Body.CopyToAsync(cuerpo, peticion.HttpContext.RequestAborted);
    var resultado = webhook.Recibir(cuerpo.GetBuffer().AsSpan(0, (int)cuerpo.Length), peticion.Headers["X-Hub-Signature-256"], peticion.Headers["X-GitHub-Event"]);
    // GitHub espera la respuesta como mucho 10 segundos: se contesta ya y se despliega después.
    return resultado.Resultado switch
    {
        ResultadoWebhook.FirmaNoValida => Results.Problem(resultado.Mensaje, statusCode: StatusCodes.Status401Unauthorized),
        // GitHub crea los webhooks como formulario por defecto: con un error se ve en su panel que no funciona.
        ResultadoWebhook.ContenidoNoValido => Results.Problem(resultado.Mensaje, statusCode: StatusCodes.Status400BadRequest),
        _ => Results.Json(new { resultado.Mensaje, Despliegues = resultado.Despliegues.Select(d => d.Id) },
            statusCode: resultado.Resultado == ResultadoWebhook.Encolado ? StatusCodes.Status202Accepted : StatusCodes.Status200OK)
    };
});

var api = app.MapGroup("/api").AddEndpointFilter(async (contexto, siguiente) =>
{
    var http = contexto.HttpContext;
    var esperado = "Bearer " + http.RequestServices.GetRequiredService<IOptions<Opciones>>().Value.TokenApi;
    return CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(http.Request.Headers.Authorization.ToString())), SHA256.HashData(Encoding.UTF8.GetBytes(esperado)))
        ? await siguiente(contexto)
        : Results.Problem("Falta el token o no es válido.", statusCode: StatusCodes.Status401Unauthorized);
});
// Elegidos uno a uno: la configuración completa contiene tokens y secretos.
api.MapGet("/aplicaciones", async (ConsultarAplicaciones consultar, IOptions<Opciones> opciones, CancellationToken ct) => (await consultar.EjecutarAsync(ct)).Select(e => new
{
    e.Aplicacion.Nombre, e.Aplicacion.Repositorio, e.Aplicacion.Rama, e.Aplicacion.RutaSalud, e.Aplicacion.DrenajeSegundos, e.Aplicacion.MemoriaMb, e.Aplicacion.Cpus, e.Aplicacion.EsperarTests,
    ConMigracion = e.Aplicacion.ComandoMigracion.Count > 0, EnGitHub = e.Aplicacion.Url is null,
    Direcciones = e.Aplicacion.Dominios.Select(d => (opciones.Value.Https ? "https://" : "http://") + d),
    e.Activo, Colores = e.Colores.Select(c => new { c.Color, c.Contenedor?.Sha, EnMarcha = c.Contenedor?.EnMarcha ?? false }), e.Fallo, e.Error, e.Ultimo
}));
api.MapGet("/despliegues", (string? aplicacion, ConsultarDespliegues consultar) => consultar.Listar(aplicacion));
api.MapGet("/despliegues/{id}", (string id, ConsultarDespliegues consultar) => consultar.Obtener(id) is { } d ? Results.Ok(d) : Results.NotFound());
// Con desde (caracteres ya leídos) devuelve solo lo nuevo: el panel lo sigue en directo y puede ocupar varios megas.
api.MapGet("/despliegues/{id}/log", (string id, int? desde, ConsultarDespliegues consultar) =>
    consultar.LeerLog(id, desde ?? 0) is { } log ? Results.Text(log) : Results.NotFound());
// Sin sha despliega la punta de la rama; con uno anterior, vuelve atrás.
api.MapPost("/aplicaciones/{nombre}/desplegar", async (string nombre, string? sha, SolicitarDespliegue solicitar, CancellationToken ct) =>
{
    try { return await solicitar.ManualAsync(nombre, sha is null ? null : CommitSha.Crear(sha), ct) is { } d ? Results.Json(d, statusCode: StatusCodes.Status202Accepted) : Results.NotFound(); }
    catch (Exception ex) when (ex is DominioException or OperacionException) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest); }
});
app.Run();

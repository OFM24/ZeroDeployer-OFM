using ZeroDeployer.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile(
    builder.Configuration["ZeroDeployer:FicheroAplicaciones"] ?? "/config/aplicaciones.json",
    optional: false
);
Secretos.Resolver(builder.Configuration, "Aplicaciones", Environment.GetEnvironmentVariable);
var aplicaciones = OpcionesAplicacion.Leer(builder.Configuration);

builder.Services.AgregarZeroDeployer(aplicaciones);
builder.Services.ConfigureHttpJsonOptions(o => Json.Configurar(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.Limits.MaxRequestBodySize = 25 * 1024 * 1024; // El máximo que envía GitHub.
});

var app = builder.Build();
foreach (var a in aplicaciones.Where(a => a.Entorno.AppConfigUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true))
    app.Logger.LogWarning("{Aplicacion}: AppConfigUrl es http, así que sus secretos viajan sin cifrar. Usa https.", a.Nombre);

app.UseExceptionHandler();
app.UsarCabecerasDeSeguridad();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapearEndpoints();
app.Run();

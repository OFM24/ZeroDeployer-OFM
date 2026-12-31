using System.Text.Json;
using System.Text.Json.Serialization;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

// Lo que responde la API. El panel lo describe en web/src/tipos.ts, y un test comprueba que coinciden.

public sealed record RespuestaDespliegue(
    string Id,
    string Aplicacion,
    string Sha,
    Origen Origen,
    Estado Estado,
    Color? Color,
    string? Motivo,
    DateTime Creado,
    DateTime? Terminado,
    bool HaTerminado
)
{
    public static RespuestaDespliegue De(Despliegue d) =>
        new(d.Id, d.Aplicacion, d.Sha.Valor, d.Origen, d.Estado, d.Color, d.Motivo, d.Creado, d.Terminado, d.HaTerminado);
}

/// <param name="Sha">Null: ese color está libre.</param>
public sealed record RespuestaColor(Color Color, string? Sha, bool EnMarcha)
{
    public static RespuestaColor De(EstadoColor c) => new(c.Color, c.Contenedor?.Sha.Valor, c.Contenedor?.EnMarcha ?? false);
}

/// <summary>Sus datos se eligen uno a uno: la configuración completa contiene tokens y secretos.</summary>
public sealed record RespuestaAplicacion(
    string Nombre,
    string Repositorio,
    string Rama,
    string RutaSalud,
    int DrenajeSegundos,
    int MemoriaMb,
    decimal Cpus,
    bool EsperarTests,
    bool ConMigracion,
    bool EnGitHub,
    IReadOnlyList<string> Direcciones,
    Color? Activo,
    IReadOnlyList<RespuestaColor> Colores,
    string? Fallo,
    string? Error,
    RespuestaDespliegue? Ultimo
)
{
    /// <param name="https">El proxy atiende con https.</param>
    public static RespuestaAplicacion De(EstadoAplicacion estado, bool https)
    {
        var app = estado.Aplicacion;
        return new(
            app.Nombre,
            app.Codigo.Repositorio,
            app.Codigo.Rama,
            app.Salud.Ruta,
            app.Plazos.DrenajeSegundos,
            app.Limites.MemoriaMb,
            app.Limites.Cpus,
            app.GitHub.EsperarTests,
            app.Migracion.Hay,
            app.Codigo.EnGitHub,
            app.Dominios.Select(d => (https ? "https://" : "http://") + d).ToList(),
            estado.Activo,
            estado.Colores.Select(RespuestaColor.De).ToList(),
            estado.Fallo,
            estado.Error,
            estado.Ultimo is { } ultimo ? RespuestaDespliegue.De(ultimo) : null
        );
    }
}

/// <summary>Se ve en GitHub, en el historial de entregas del webhook.</summary>
/// <param name="Despliegues">El id de cada uno.</param>
public sealed record RespuestaPush(string Mensaje, IReadOnlyList<string> Despliegues);

public static class Json
{
    public static void Configurar(JsonSerializerOptions opciones) => opciones.Converters.Add(new JsonStringEnumConverter());
}

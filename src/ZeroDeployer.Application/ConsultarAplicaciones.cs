using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <param name="Contenedor">Null: ese color está libre.</param>
public sealed record EstadoColor(Color Color, Contenedor? Contenedor);

/// <param name="Activo">El color que recibe el tráfico; null si nunca se ha desplegado.</param>
/// <param name="Fallo">Por qué no responde la versión activa; null si está sana.</param>
/// <param name="Error">No se ha podido averiguar el estado: lo demás no es de fiar.</param>
public sealed record EstadoAplicacion(
    Aplicacion Aplicacion,
    Color? Activo,
    IReadOnlyList<EstadoColor> Colores,
    string? Fallo,
    string? Error,
    Despliegue? Ultimo
);

/// <summary>Cómo está cada aplicación en este momento. Solo mira.</summary>
public class ConsultarAplicaciones(
    IReadOnlyList<Aplicacion> aplicaciones,
    IProxy proxy,
    IContenedores contenedores,
    ISondaSalud sonda,
    IRegistro registro
)
{
    public Task<EstadoAplicacion[]> EjecutarAsync(CancellationToken ct) => Task.WhenAll(aplicaciones.Select(a => ConsultarAsync(a, ct)));

    private async Task<EstadoAplicacion> ConsultarAsync(Aplicacion app, CancellationToken ct)
    {
        var ultimo = registro.Listar(app.Nombre, 1).FirstOrDefault();
        try
        {
            var activo = await proxy.ActivoAsync(app, ct);
            var colores = new List<EstadoColor>();
            foreach (var color in Enum.GetValues<Color>())
                colores.Add(new(color, await contenedores.BuscarAsync(app, color, ct)));
            return new(app, activo, colores, activo is { } a ? await sonda.ProbarAsync(app, a, ct) : null, null, ultimo);
        }
        // Que una no se pueda consultar no debe ocultar las demás.
        catch (OperacionException ex)
        {
            return new(app, null, [], null, ex.Message, ultimo);
        }
    }
}

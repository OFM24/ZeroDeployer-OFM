using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>El historial y el log de cada despliegue. Solo mira.</summary>
public class ConsultarDespliegues(IRegistro registro)
{
    private const int Maximo = 50;

    /// <summary>Los últimos, del más reciente al más antiguo.</summary>
    /// <param name="aplicacion">Null: de todas.</param>
    public IReadOnlyList<Despliegue> Listar(string? aplicacion) => registro.Listar(aplicacion, Maximo);

    /// <returns>Null si no existe o ya no se conserva.</returns>
    public Despliegue? Obtener(string id) => registro.Obtener(id);

    /// <param name="desde">Caracteres ya leídos: devuelve solo lo nuevo. El log puede ocupar varios megas y se sigue en directo.</param>
    /// <returns>Null si el despliegue no existe.</returns>
    public string? LeerLog(string id, int desde = 0)
    {
        if (registro.Obtener(id) is null)
            return null;
        var log = registro.LeerLog(id);
        return desde > 0 ? log[Math.Min(desde, log.Length)..] : log;
    }
}

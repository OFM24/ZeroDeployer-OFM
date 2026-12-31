using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Fallo esperable de una herramienta externa (git, Docker, proxy). El mensaje se puede enviar en un aviso.</summary>
public class OperacionException(string mensaje, Exception? causa = null) : Exception(mensaje, causa);

public interface IGit
{
    /// <summary>Último commit de la rama configurada.</summary>
    Task<CommitSha> PuntaAsync(Aplicacion app, CancellationToken ct);

    /// <summary>Descarga el commit en un directorio temporal, que se borra al liberarlo.</summary>
    Task<ICodigo> DescargarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct);
}

public interface ICodigo : IDisposable
{
    string Directorio { get; }
}

public enum EstadoTests
{
    SinEmpezar,
    EnMarcha,
    Superados,
    Fallidos,
}

/// <param name="Detalle">Cuáles faltan o han fallado.</param>
public sealed record ResultadoTests(EstadoTests Estado, string Detalle = "");

public interface ITests
{
    /// <exception cref="OperacionException">No hay permiso o el repositorio no existe. Un fallo pasajero no la lanza: cuenta
    /// como en marcha.</exception>
    Task<ResultadoTests> ConsultarAsync(Aplicacion app, CommitSha sha, CancellationToken ct);
}

public interface IEstadoCommit
{
    /// <summary>No lanza excepciones: no poder publicarlo no cambia el resultado del despliegue.</summary>
    Task PublicarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct);
}

public interface IVariables
{
    /// <summary>Las que la aplicación guarda fuera; ninguna si no usa esta opción.</summary>
    Task<IReadOnlyDictionary<string, string>> ObtenerAsync(Aplicacion app, CancellationToken ct);
}

public sealed record Contenedor(CommitSha Sha, bool EnMarcha);

public interface IContenedores
{
    Task<bool> ExisteImagenAsync(Aplicacion app, CommitSha sha, CancellationToken ct);
    Task ConstruirAsync(Aplicacion app, CommitSha sha, string directorio, Action<string> log, CancellationToken ct);

    /// <summary>
    /// Ejecuta la migración con la imagen de ese commit. Si quedó otra en marcha de antes, espera a que acabe. Si se cancela
    /// <paramref name="ct"/> no la interrumpe: a medias podría dejar mal la base de datos.
    /// </summary>
    Task MigrarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct);

    /// <summary>Arranca el color con la imagen de ese commit, sustituyendo los restos que hubiera de ese mismo color.</summary>
    Task ArrancarAsync(Aplicacion app, Color color, CommitSha sha, CancellationToken ct);

    /// <summary>A partir de aquí Docker lo reinicia si se cae. Antes no, para que un arranque fallido no se disimule.</summary>
    Task ConsolidarAsync(Aplicacion app, Color color, CancellationToken ct);
    Task<Contenedor?> BuscarAsync(Aplicacion app, Color color, CancellationToken ct);
    Task<string> LogsAsync(Aplicacion app, Color color, CancellationToken ct);

    /// <summary>SIGTERM, espera a que termine y lo borra. No falla si no existe.</summary>
    Task RetirarAsync(Aplicacion app, Color color, CancellationToken ct);

    /// <summary>Conserva las imágenes más recientes, para poder volver a ellas sin construir.</summary>
    Task LimpiarImagenesAsync(Aplicacion app, CommitSha enUso, CancellationToken ct);

    /// <summary>Reduce la caché de build a su tamaño máximo.</summary>
    Task LimpiarCacheAsync(CancellationToken ct);
}

public interface IProxy
{
    /// <summary>Lo deja listo para recibir rutas. Se puede repetir.</summary>
    Task PrepararAsync(CancellationToken ct);

    /// <summary>Color que recibe el tráfico, o null si la aplicación aún no tiene ruta. Es la única fuente de verdad.</summary>
    Task<Color?> ActivoAsync(Aplicacion app, CancellationToken ct);
    Task CambiarAsync(Aplicacion app, Color color, CancellationToken ct);
}

public interface ISondaSalud
{
    /// <summary>Null si ha respondido 200; si no, qué ha pasado.</summary>
    Task<string?> ProbarAsync(Aplicacion app, Color color, CancellationToken ct);
}

public interface IAvisos
{
    /// <summary>No lanza excepciones: no poder avisar no cambia el resultado del despliegue.</summary>
    Task AvisarAsync(Despliegue terminado);

    /// <param name="fallo">Null: la aplicación vuelve a responder.</param>
    Task AvisarSaludAsync(Aplicacion app, string? fallo);
}

/// <summary>Guarda un historial limitado. Lo que no ha terminado no se borra nunca.</summary>
public interface IRegistro
{
    void Guardar(Despliegue despliegue);
    Despliegue? Obtener(string id);

    /// <summary>Del más reciente al más antiguo.</summary>
    IReadOnlyList<Despliegue> Listar(string? aplicacion, int maximo);
    IReadOnlyList<Despliegue> SinTerminar();
    void Anotar(string id, string linea);

    /// <summary>Salida de un programa. Se puede recortar si es enorme; lo anotado con <see cref="Anotar"/>, no.</summary>
    void AnotarSalida(string id, string linea);
    string LeerLog(string id);
}

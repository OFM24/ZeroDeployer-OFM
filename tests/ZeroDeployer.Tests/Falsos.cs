using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

/// <summary>Servidor simulado: anota en <see cref="Pasos"/> lo que se le pide, en orden.</summary>
public class ServidorFalso : IGit, IContenedores, IProxy, ISondaSalud, IAvisos, IRegistro
{
    public List<string> Pasos { get; } = [];
    public Dictionary<Color, Contenedor> Contenedores { get; } = [];
    public HashSet<CommitSha> Imagenes { get; } = [];
    public Dictionary<string, Despliegue> Guardados { get; } = [];
    public string Log = "";
    public Color? Activo;
    public CommitSha? Punta;
    public Func<string?> Salud = () => null;
    public Action AlConstruir = () => { };
    public Action AlArrancar = () => { };
    public Action AntesDeCambiar = () => { };
    public Action DespuesDeCambiar = () => { };
    public Action AlRetirar = () => { };

    public Task<CommitSha> PuntaAsync(Aplicacion app, CancellationToken ct) => Task.FromResult(Punta!);
    public Task<ICodigo> DescargarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct) => Task.FromResult<ICodigo>(new Codigo());
    public Task<bool> ExisteImagenAsync(Aplicacion app, CommitSha sha, CancellationToken ct) => Task.FromResult(Imagenes.Contains(sha));
    public Task ConstruirAsync(Aplicacion app, CommitSha sha, string directorio, Action<string> log, CancellationToken ct)
    {
        Pasos.Add("construir");
        AlConstruir();
        Imagenes.Add(sha);
        return Task.CompletedTask;
    }
    public Task ArrancarAsync(Aplicacion app, Color color, CommitSha sha, CancellationToken ct)
    {
        Pasos.Add($"arrancar {color}");
        Contenedores[color] = new(sha, true);
        AlArrancar();
        return Task.CompletedTask;
    }
    public Task ConsolidarAsync(Aplicacion app, Color color, CancellationToken ct) => Task.CompletedTask;
    public Task<Contenedor?> BuscarAsync(Aplicacion app, Color color, CancellationToken ct) => Task.FromResult(Contenedores.GetValueOrDefault(color));
    public Task<string> LogsAsync(Aplicacion app, Color color, CancellationToken ct) => Task.FromResult("excepción al conectar");
    public Task RetirarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        AlRetirar();
        if (Contenedores.Remove(color)) Pasos.Add($"retirar {color}");
        return Task.CompletedTask;
    }
    public Task LimpiarImagenesAsync(Aplicacion app, CommitSha enUso, CancellationToken ct) => Task.CompletedTask;
    public Task<Color?> ActivoAsync(Aplicacion app, CancellationToken ct) => Task.FromResult(Activo);
    public Task CambiarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        AntesDeCambiar();
        Pasos.Add($"tráfico a {color}");
        Activo = color;
        DespuesDeCambiar();
        return Task.CompletedTask;
    }
    public Task<string?> ProbarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        Pasos.Add("salud");
        return Task.FromResult(Salud());
    }
    public Task AvisarFalloAsync(Despliegue despliegue, string detalle) { Pasos.Add("aviso"); return Task.CompletedTask; }
    public void Guardar(Despliegue d) => Guardados[d.Id] = d;
    public Despliegue? Obtener(string id) => Guardados.GetValueOrDefault(id);
    public IReadOnlyList<Despliegue> Listar(string? aplicacion, int maximo) => [.. Guardados.Values];
    public IReadOnlyList<Despliegue> SinTerminar() => Guardados.Values.Where(d => !d.HaTerminado).ToList();
    public void Anotar(string id, string linea) => Log += linea + "\n";
    public string LeerLog(string id) => Log;

    private sealed class Codigo : ICodigo
    {
        public string Directorio => "";
        public void Dispose() { }
    }
}

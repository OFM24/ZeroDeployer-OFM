using Microsoft.Extensions.Logging.Abstractions;
using ZeroDeployer.Api;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public static class Ejemplos
{
    /// <summary>Válida y con lo mínimo. Cada prueba cambia solo lo que le importa.</summary>
    public static readonly OpcionesAplicacion Tienda = new()
    {
        Nombre = "tienda",
        Repositorio = "ofm/tienda",
        Dominios = ["tienda.example.com"],
    };
}

/// <summary>Las esperas acaban al momento, pero para el código ha pasado su tiempo.</summary>
public class RelojRapido : TimeProvider
{
    private long _adelanto;

    public override long GetTimestamp() => base.GetTimestamp() + Interlocked.Read(ref _adelanto);

    public override ITimer CreateTimer(TimerCallback aviso, object? estado, TimeSpan espera, TimeSpan periodo)
    {
        Interlocked.Add(ref _adelanto, (long)(espera.TotalSeconds * TimestampFrequency));
        return base.CreateTimer(aviso, estado, TimeSpan.Zero, periodo);
    }
}

public static class Recorridos
{
    /// <summary>Lo lleva hasta ese estado por los pasos obligatorios, sin tests ni migración.</summary>
    public static Despliegue LlevarA(this Despliegue despliegue, Estado hasta, Color color)
    {
        Estado[] pasos =
        [
            Estado.Construyendo,
            Estado.Arrancando,
            Estado.Verificando,
            Estado.CambiandoTrafico,
            Estado.Drenando,
            Estado.Revirtiendo,
        ];
        foreach (var paso in pasos.TakeWhile(p => despliegue.Estado != hasta))
            despliegue.Avanzar(paso, color);
        Assert.Equal(hasta, despliegue.Estado);
        return despliegue;
    }
}

/// <summary>Servidor simulado: anota en <see cref="Pasos"/> lo que se le pide, en orden.</summary>
public class ServidorFalso : IGit, ITests, IEstadoCommit, IVariables, IContenedores, IProxy, ISondaSalud, IAvisos, IRegistro
{
    public List<string> Pasos { get; } = [];
    public Dictionary<Color, Contenedor> Contenedores { get; } = [];
    public HashSet<CommitSha> Imagenes { get; } = [];
    public Dictionary<string, Despliegue> Guardados { get; } = [];
    public string Log = "";
    public int CachesLimpiadas;
    public Color? Activo;
    public CommitSha? Punta;
    public Func<Color, string?> Salud = _ => null;
    public Func<ResultadoTests> Tests = () => throw new InvalidOperationException("No debía consultar los tests.");
    public List<Estado> Publicados { get; } = [];
    public Action AlConstruir = () => { };
    public Action AlArrancar = () => { };
    public Action AntesDeCambiar = () => { };
    public Action DespuesDeCambiar = () => { };
    public Action AlRetirar = () => { };
    public Action AlConsultarActivo = () => { };
    public Action<Despliegue> AlGuardar = _ => { };

    public Desplegar CrearDesplegar()
    {
        var (log, reloj) = (NullLogger<Desplegar>.Instance, new RelojRapido());
        return new(
            new(this, this, this, reloj),
            new(this, this, this, new TurnosBuild(1)),
            new(this, this, this, reloj, log),
            new(this, this, this, reloj, log),
            this,
            this,
            log
        );
    }

    public Recuperar CrearRecuperar(params Aplicacion[] aplicaciones) => CrearRecuperar(new Cola(aplicaciones, this, TimeProvider.System));

    public Recuperar CrearRecuperar(Cola cola) =>
        new(
            this,
            this,
            this,
            this,
            new(this, this, this, TimeProvider.System, NullLogger<Desplegar>.Instance),
            cola,
            TimeProvider.System,
            NullLogger<Recuperar>.Instance
        );

    public Task<CommitSha> PuntaAsync(Aplicacion app, CancellationToken ct) => Task.FromResult(Punta!);

    public Task<ResultadoTests> ConsultarAsync(Aplicacion app, CommitSha sha, CancellationToken ct) => Task.FromResult(Tests());

    public Task PublicarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        Publicados.Add(despliegue.Estado);
        return Task.CompletedTask;
    }

    public Task<ICodigo> DescargarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct) =>
        Task.FromResult<ICodigo>(new Codigo());

    public Task<bool> ExisteImagenAsync(Aplicacion app, CommitSha sha, CancellationToken ct) => Task.FromResult(Imagenes.Contains(sha));

    public Task ConstruirAsync(Aplicacion app, CommitSha sha, string directorio, Action<string> log, CancellationToken ct)
    {
        Pasos.Add("construir");
        AlConstruir();
        Imagenes.Add(sha);
        return Task.CompletedTask;
    }

    public Func<Dictionary<string, string>> Externas = () => [];
    public Action AlMigrar = () => { };
    public IReadOnlyDictionary<string, string> VariablesUsadas = new Dictionary<string, string>();

    public Task<IReadOnlyDictionary<string, string>> ObtenerAsync(Aplicacion app, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(Externas());

    public Task MigrarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct)
    {
        Pasos.Add("migrar");
        VariablesUsadas = app.Entorno.Variables;
        AlMigrar();
        return Task.CompletedTask;
    }

    public Task ArrancarAsync(Aplicacion app, Color color, CommitSha sha, CancellationToken ct)
    {
        VariablesUsadas = app.Entorno.Variables;
        Pasos.Add($"arrancar {color}");
        Contenedores[color] = new(sha, true);
        AlArrancar();
        return Task.CompletedTask;
    }

    public Task ConsolidarAsync(Aplicacion app, Color color, CancellationToken ct) => Task.CompletedTask;

    public Task<Contenedor?> BuscarAsync(Aplicacion app, Color color, CancellationToken ct) =>
        Task.FromResult(Contenedores.GetValueOrDefault(color));

    public Task<string> LogsAsync(Aplicacion app, Color color, CancellationToken ct) => Task.FromResult("excepción al conectar");

    public Task RetirarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        AlRetirar();
        if (Contenedores.Remove(color))
            Pasos.Add($"retirar {color}");
        return Task.CompletedTask;
    }

    public Task LimpiarImagenesAsync(Aplicacion app, CommitSha enUso, CancellationToken ct) => Task.CompletedTask;

    public Task LimpiarCacheAsync(CancellationToken ct)
    {
        CachesLimpiadas++;
        return Task.CompletedTask;
    }

    public Task PrepararAsync(CancellationToken ct) => Task.CompletedTask;

    public Task<Color?> ActivoAsync(Aplicacion app, CancellationToken ct)
    {
        AlConsultarActivo();
        return Task.FromResult(Activo);
    }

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
        return Task.FromResult(Salud(color));
    }

    public Task AvisarAsync(Despliegue terminado)
    {
        Pasos.Add($"aviso {terminado.Estado}");
        return Task.CompletedTask;
    }

    public Task AvisarSaludAsync(Aplicacion app, string? fallo)
    {
        Pasos.Add(fallo is null ? "aviso recuperada" : "aviso caída");
        return Task.CompletedTask;
    }

    public void Guardar(Despliegue d)
    {
        AlGuardar(d);
        Guardados[d.Id] = d;
    }

    public Despliegue? Obtener(string id) => Guardados.GetValueOrDefault(id);

    public IReadOnlyList<Despliegue> Listar(string? aplicacion, int maximo) => [.. Guardados.Values];

    public IReadOnlyList<Despliegue> SinTerminar() => Guardados.Values.Where(d => !d.HaTerminado).ToList();

    public void Anotar(string id, string linea) => Log += linea + "\n";

    public void AnotarSalida(string id, string linea) => Anotar(id, linea);

    public string LeerLog(string id) => Log;

    private sealed class Codigo : ICodigo
    {
        public string Directorio => "";

        public void Dispose() { }
    }
}

using Microsoft.Extensions.Logging.Abstractions;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

/// <summary>El log entero de cada desenlace. El panel saca de él las fases y sus tiempos: ni el orden ni los textos son un detalle.</summary>
public class LogDelDespliegueTests
{
    private static readonly CommitSha A = CommitSha.Crear(new('a', 40));
    private static readonly CommitSha B = CommitSha.Crear(new('b', 40));
    private static readonly Aplicacion App = new Aplicacion
    {
        Nombre = "tienda",
        Repositorio = "ofm/tienda",
        Dominios = ["tienda.example.com"],
        DrenajeSegundos = 2,
        SaludIntervaloSegundos = 1,
        SaludTimeoutSegundos = 5
    }.Validar();

    private readonly ServidorFalso _servidor = new();

    private Desplegar Caso =>
        new(_servidor, _servidor, _servidor, _servidor, _servidor, _servidor, _servidor, _servidor, _servidor, new TurnosBuild(1), new RelojRapido(), NullLogger<Desplegar>.Instance);

    /// <summary>B sobre A, que está en Blue.</summary>
    private async Task<Despliegue> DesplegarSobreBlueAsync(Aplicacion? app = null, Origen origen = Origen.Manual, CancellationToken ct = default)
    {
        (_servidor.Activo, _servidor.Contenedores[Color.Blue], _servidor.Punta) = (Color.Blue, new(A, true), B);
        var d = new Despliegue(App.Nombre, B, origen, DateTime.UtcNow);
        await Caso.EjecutarAsync(app ?? App, d, ct);
        return d;
    }

    private void ComprobarLog(params string[] lineas) => Assert.Equal(lineas, _servidor.Log.TrimEnd('\n').Split('\n'));

    private void EnfermarConTrafico() => _servidor.Salud = c => c == Color.Green && _servidor.Activo == Color.Green ? "HTTP 500" : null;

    [Fact]
    public async Task Con_todas_las_fases()
    {
        var tests = new Queue<ResultadoTests>([new(EstadoTests.SinEmpezar), new(EstadoTests.EnMarcha, "CI"), new(EstadoTests.EnMarcha, "CI"), new(EstadoTests.Superados)]);
        _servidor.Tests = tests.Dequeue;
        _servidor.Externas = () => new() { ["B"] = "x" };
        var salud = new Queue<string?>(["no acepta conexiones", null, null, "HTTP 503", null]);
        _servidor.Salud = _ => salud.Dequeue();
        var app = (App with { EsperarTests = true, PublicarEstado = true, TokenGit = "x", ComandoMigracion = ["--migrar"] }).Validar();

        var d = await DesplegarSobreBlueAsync(app, Origen.Webhook);

        Assert.Equal((Estado.Completado, (string?)null), (d.Estado, d.Motivo));
        ComprobarLog(
            "== EsperandoTests",
            "Tests: SinEmpezar",
            "Tests: EnMarcha CI",
            "Tests: Superados",
            "== Construyendo",
            "1 variables leídas de AppConfig.",
            "== Migrando",
            "== Arrancando",
            "== Verificando",
            "/health: no acepta conexiones",
            "/health: 200 OK",
            "== CambiandoTrafico",
            "== Drenando",
            "Esperando 2 s a que Blue termine sus peticiones.",
            "/health: HTTP 503 (1 de 3)",
            "== Completado");
        Assert.Equal([Estado.EsperandoTests, Estado.Construyendo, Estado.Completado], _servidor.Publicados);
        Assert.Equal(1, _servidor.CachesLimpiadas);
    }

    [Fact]
    public async Task Al_volver_a_la_anterior()
    {
        _servidor.Imagenes.Add(B);
        EnfermarConTrafico();

        Assert.Equal(Estado.Revertido, (await DesplegarSobreBlueAsync(App with { DrenajeSegundos = 10 })).Estado);

        ComprobarLog(
            "== Construyendo",
            "La imagen ya existe: se reutiliza.",
            "== Arrancando",
            "== Verificando",
            "/health: 200 OK",
            "== CambiandoTrafico",
            "== Drenando",
            "Esperando 10 s a que Blue termine sus peticiones.",
            "/health: HTTP 500 (1 de 3)",
            "/health: HTTP 500 (2 de 3)",
            "/health: HTTP 500 (3 de 3)",
            "== Revirtiendo",
            "-- Logs de Green",
            "excepción al conectar",
            "--",
            "== Revertido: La versión nueva ha dejado de estar sana con tráfico real: HTTP 500.");
        Assert.Equal([Estado.Construyendo, Estado.Revertido], _servidor.Publicados);
    }

    [Fact]
    public async Task Si_falla_la_verificacion()
    {
        _servidor.Salud = _ => "HTTP 500";
        Assert.Equal(Estado.Fallido, (await DesplegarSobreBlueAsync(App with { SaludTimeoutSegundos = 2 })).Estado);
        Assert.EndsWith(
            "== Verificando\n/health: HTTP 500\n/health: HTTP 500\n-- Logs de Green\nexcepción al conectar\n--\n== Fallido: /health no ha respondido 200 en 2 s. Último intento: HTTP 500\n",
            _servidor.Log);
    }

    [Fact]
    public async Task Un_error_inesperado_no_se_cuenta_en_el_motivo()
    {
        _servidor.AlConstruir = () => throw new InvalidOperationException("detalle interno");
        var d = await DesplegarSobreBlueAsync();
        Assert.Equal((Estado.Fallido, "Error inesperado. Mira el log del servicio."), (d.Estado, d.Motivo));
        ComprobarLog("== Construyendo", "== Fallido: Error inesperado. Mira el log del servicio.");
    }

    [Fact]
    public async Task Si_el_proxy_cae_al_confirmar_la_vuelta_atras_conserva_las_dos_y_lo_cuenta_todo()
    {
        EnfermarConTrafico();
        _servidor.DespuesDeCambiar = () =>
        {
            if (_servidor.Activo == Color.Blue) _servidor.AlConsultarActivo = () => throw new OperacionException("El proxy no responde.");
        };
        var d = await DesplegarSobreBlueAsync(App with { DrenajeSegundos = 10 });
        Assert.Equal((Estado.Completado, "La versión nueva ha dejado de estar sana con tráfico real: HTTP 500. El proxy no responde."), (d.Estado, d.Motivo));
        Assert.Equal(2, _servidor.Contenedores.Count);
        Assert.Equal("aviso Completado", _servidor.Pasos[^1]);
    }

    [Fact]
    public async Task Si_no_se_puede_guardar_justo_tras_el_cambio_no_borra_la_que_atiende()
    {
        _servidor.AlGuardar = d =>
        {
            if (d.Estado == Estado.Drenando) throw new IOException("disco lleno");
        };
        var d = await DesplegarSobreBlueAsync();
        Assert.Equal(Estado.Fallido, d.Estado);
        Assert.Equal(2, _servidor.Contenedores.Count);
        Assert.EndsWith("== CambiandoTrafico\nGreen está recibiendo tráfico: no se borra.\n== Fallido: Error inesperado. Mira el log del servicio.\n", _servidor.Log);
    }

    [Fact]
    public async Task Al_apagarse_el_servicio_queda_a_medias_sin_deshacer_nada()
    {
        using var apagado = new CancellationTokenSource();
        _servidor.AlArrancar = () =>
        {
            apagado.Cancel();
            apagado.Token.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesplegarSobreBlueAsync(ct: apagado.Token));
        Assert.Equal((Estado.Arrancando, Color.Green), (_servidor.SinTerminar().Single().Estado, _servidor.SinTerminar().Single().Color));
        Assert.Equal(["construir", "arrancar Green"], _servidor.Pasos);
        Assert.Equal(0, _servidor.CachesLimpiadas);
    }
}

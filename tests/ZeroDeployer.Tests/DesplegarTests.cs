using Microsoft.Extensions.Logging.Abstractions;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class DesplegarTests
{
    private static readonly CommitSha A = CommitSha.Crear(new('a', 40)), B = CommitSha.Crear(new('b', 40)), C = CommitSha.Crear(new('c', 40));
    private static readonly Aplicacion App = new Aplicacion { Nombre = "tienda", Repositorio = "ofm/tienda", Dominios = ["tienda.example.com"], DrenajeSegundos = 0, SaludIntervaloSegundos = 1, SaludTimeoutSegundos = 1 }.Validar();
    private readonly ServidorFalso _servidor = new();
    private Desplegar Caso => new(_servidor, _servidor, _servidor, _servidor, _servidor, _servidor, TimeProvider.System, NullLogger<Desplegar>.Instance);

    private async Task<Despliegue> DesplegarAsync(CommitSha sha, Origen origen = Origen.Manual)
    {
        var d = new Despliegue(App.Nombre, sha, origen, DateTime.UtcNow);
        await Caso.EjecutarAsync(App, d, default);
        return d;
    }

    private async Task ConBlueEnProduccionAsync()
    {
        await DesplegarAsync(A);
        Assert.Equal(Color.Blue, _servidor.Activo);
        _servidor.Pasos.Clear();
    }

    [Fact]
    public async Task Cambia_el_trafico_solo_cuando_la_nueva_esta_sana_y_luego_retira_la_antigua()
    {
        await ConBlueEnProduccionAsync();
        var respuestas = new Queue<string?>(["no acepta conexiones", null]);
        _servidor.Salud = respuestas.Dequeue;
        var app = App with { SaludTimeoutSegundos = 5 };
        var d = new Despliegue(App.Nombre, B, Origen.Manual, DateTime.UtcNow);
        await Caso.EjecutarAsync(app, d, default);

        Assert.Equal(["construir", "arrancar Green", "salud", "salud", "tráfico a Green", "retirar Blue"], _servidor.Pasos);
        Assert.Equal((Estado.Completado, (string?)null), (d.Estado, d.Motivo));
        Assert.Equal(Color.Blue, (await DesplegarAsync(C)).Color); // Y vuelta: los colores se alternan.
    }

    [Theory]
    [InlineData("build")]
    [InlineData("salud")]
    [InlineData("parado")]
    [InlineData("proxy")]
    public async Task Si_algo_falla_antes_del_cambio_la_actual_no_se_toca(string fallo)
    {
        await ConBlueEnProduccionAsync();
        if (fallo == "build") _servidor.AlConstruir = () => throw new OperacionException("roto");
        if (fallo is "salud" or "parado") _servidor.Salud = () => "HTTP 500";
        if (fallo == "parado") _servidor.AlArrancar = () => _servidor.Contenedores[Color.Green] = new(B, false);
        if (fallo == "proxy") _servidor.AntesDeCambiar = () => throw new OperacionException("caído");

        var d = await DesplegarAsync(B);

        Assert.Equal(Estado.Fallido, d.Estado);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
        Assert.Equal("aviso", _servidor.Pasos[^1]);
        if (fallo != "build") Assert.Contains("excepción al conectar", _servidor.Log);
    }

    [Fact]
    public async Task Si_el_proxy_cambia_pero_se_pierde_su_respuesta_el_despliegue_sigue()
    {
        await ConBlueEnProduccionAsync();
        _servidor.DespuesDeCambiar = () => throw new OperacionException("timeout");
        Assert.Equal(Estado.Completado, (await DesplegarAsync(B)).Estado);
        Assert.Equal([Color.Green], _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task Un_fallo_al_retirar_la_antigua_no_cuenta_como_despliegue_fallido()
    {
        await ConBlueEnProduccionAsync();
        _servidor.AlRetirar = () => throw new OperacionException("ocupado");
        var d = await DesplegarAsync(B);
        Assert.Equal(Estado.Completado, d.Estado);
        Assert.Contains("ocupado", d.Motivo);
        Assert.Contains(Color.Green, _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task Un_webhook_antiguo_o_repetido_no_despliega_nada()
    {
        await ConBlueEnProduccionAsync();
        _servidor.Punta = A;
        Assert.Equal(Estado.Cancelado, (await DesplegarAsync(B, Origen.Webhook)).Estado);
        Assert.Equal(Estado.Cancelado, (await DesplegarAsync(A, Origen.Webhook)).Estado);
        Assert.Empty(_servidor.Pasos);
    }

    [Fact]
    public async Task Volver_a_un_commit_anterior_no_lo_reconstruye()
    {
        await ConBlueEnProduccionAsync();
        await DesplegarAsync(B);
        _servidor.Pasos.Clear();
        await DesplegarAsync(A);
        Assert.DoesNotContain("construir", _servidor.Pasos);
        Assert.Equal(A, _servidor.Contenedores[_servidor.Activo!.Value].Sha);
    }

    [Fact]
    public async Task Al_reiniciar_borra_lo_que_quedo_a_medias_y_lo_repite()
    {
        await ConBlueEnProduccionAsync();
        var d = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow);
        d.Avanzar(Estado.Verificando, Color.Green);
        _servidor.Guardar(d);
        _servidor.Contenedores[Color.Green] = new(B, true);

        Assert.Same(d, await Caso.RecuperarAsync(App, default));
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
        Assert.Empty(_servidor.SinTerminar());
    }

    [Fact]
    public async Task Al_reiniciar_tras_el_cambio_de_trafico_da_por_bueno_el_despliegue()
    {
        await ConBlueEnProduccionAsync();
        var d = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow);
        d.Avanzar(Estado.Drenando, Color.Green);
        _servidor.Guardar(d);
        _servidor.Contenedores[Color.Green] = new(B, true);
        _servidor.Activo = Color.Green;

        Assert.Null(await Caso.RecuperarAsync(App, default));
        Assert.Equal(Estado.Completado, d.Estado);
        Assert.Equal([Color.Green], _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task Al_reiniciar_devuelve_la_ruta_si_el_proxy_la_ha_perdido()
    {
        await ConBlueEnProduccionAsync();
        _servidor.Activo = null;
        await Caso.RecuperarAsync(App, default);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task En_la_cola_solo_espera_el_ultimo_commit()
    {
        var cola = new Cola([App], _servidor, TimeProvider.System);
        await using var lector = cola.LeerAsync(App, default).GetAsyncEnumerator();
        cola.Encolar(App, A, Origen.Webhook);
        Assert.True(await lector.MoveNextAsync()); // En marcha.
        var intermedio = cola.Encolar(App, B, Origen.Webhook);
        var ultimo = cola.Encolar(App, C, Origen.Webhook);
        Assert.True(await lector.MoveNextAsync());
        Assert.Same(ultimo, lector.Current);
        Assert.Equal(Estado.Cancelado, intermedio.Estado);
    }

    [Fact]
    public async Task El_despliegue_manual_usa_la_punta_de_la_rama_o_el_commit_pedido()
    {
        _servidor.Punta = B;
        var caso = new SolicitarDespliegue([App], new Cola([App], _servidor, TimeProvider.System), _servidor);
        Assert.Equal((B, Origen.Manual), await caso.ManualAsync("tienda", null, default) is { } d ? (d.Sha, d.Origen) : default);
        Assert.Equal(A, (await caso.ManualAsync("tienda", A, default))!.Sha);
        Assert.Null(await caso.ManualAsync("otra", A, default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc123")]
    [InlineData("--upload-pack=xxxxxxxxxxxxxxxxxxxxxxxxxx")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 50: ni SHA-1 ni SHA-256.
    public void Un_commit_no_valido_no_se_puede_crear(string? texto) => Assert.Throws<DominioException>(() => CommitSha.Crear(texto));

    [Fact]
    public void Rechaza_aplicaciones_mal_definidas()
    {
        foreach (var mala in new[]
        {
            App with { Nombre = "Mi App" }, App with { Repositorio = "tienda" }, App with { Rama = "--upload-pack=x" }, App with { Url = "ext::sh -c id" },
            App with { Dominios = [] }, App with { PuertoBlue = 8081, PuertoGreen = 8081 }, App with { RutaSalud = "health" },
            App with { Variables = new Dictionary<string, string> { ["DOCKER_HOST"] = "x" } }
        }) Assert.Throws<DominioException>(() => mala.Validar());
    }

    [Fact]
    public void El_formato_de_github_no_sale_de_su_adaptador()
    {
        Assert.DoesNotContain(typeof(Desplegar).Assembly.GetReferencedAssemblies(), a => a.Name is "System.Text.Json" or "System.Security.Cryptography");
        Assert.DoesNotContain(typeof(Desplegar).Assembly.GetTypes(), t => t.Name.Contains("GitHub") || t.Name.Contains("Webhook"));
    }

    [Fact]
    public void El_dominio_y_los_casos_de_uso_no_dependen_de_adaptadores()
    {
        Assert.All(typeof(Aplicacion).Assembly.GetReferencedAssemblies(), a => Assert.StartsWith("System.", a.Name));
        Assert.All(typeof(Desplegar).Assembly.GetReferencedAssemblies().Where(a => !a.Name!.StartsWith("System.")),
            a => Assert.Contains(a.Name, new[] { "ZeroDeployer.Domain", "Microsoft.Extensions.Logging.Abstractions" }));
    }
}

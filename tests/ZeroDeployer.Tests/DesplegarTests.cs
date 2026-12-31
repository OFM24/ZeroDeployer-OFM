using ZeroDeployer.Api;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class DesplegarTests
{
    private static readonly CommitSha A = CommitSha.Crear(new('a', 40)),
        B = CommitSha.Crear(new('b', 40)),
        C = CommitSha.Crear(new('c', 40));
    private static readonly OpcionesAplicacion Opciones = Ejemplos.Tienda with
    {
        DrenajeSegundos = 0,
        SaludIntervaloSegundos = 1,
        SaludTimeoutSegundos = 1,
    };
    private static readonly Aplicacion App = Opciones.Crear();
    private readonly ServidorFalso _servidor = new();
    private Desplegar Caso => _servidor.CrearDesplegar();
    private Recuperar Recuperar => _servidor.CrearRecuperar(App);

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
        _servidor.Salud = _ => respuestas.Dequeue();
        var app = (Opciones with { SaludTimeoutSegundos = 5 }).Crear();
        var d = new Despliegue(App.Nombre, B, Origen.Manual, DateTime.UtcNow);
        await Caso.EjecutarAsync(app, d, default);

        Assert.Equal(
            ["construir", "arrancar Green", "salud", "salud", "tráfico a Green", "retirar Blue", "aviso Completado"],
            _servidor.Pasos
        );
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
        if (fallo == "build")
            _servidor.AlConstruir = () => throw new OperacionException("roto");
        if (fallo is "salud" or "parado")
            _servidor.Salud = _ => "HTTP 500";
        if (fallo == "parado")
            _servidor.AlArrancar = () => _servidor.Contenedores[Color.Green] = new(B, false);
        if (fallo == "proxy")
            _servidor.AntesDeCambiar = () => throw new OperacionException("caído");

        var d = await DesplegarAsync(B);

        Assert.Equal(Estado.Fallido, d.Estado);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
        Assert.Equal("aviso Fallido", _servidor.Pasos[^1]);
        Assert.Equal(2, _servidor.CachesLimpiadas); // Los builds de los fallidos también ocupan.
        if (fallo != "build")
            Assert.Contains("excepción al conectar", _servidor.Log);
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

    /// <summary>Con drenaje de verdad, y Green sano solo hasta que recibe tráfico.</summary>
    private async Task<Despliegue> DesplegarUnaQueEnfermaAsync(Func<Color, string?>? salud = null)
    {
        await ConBlueEnProduccionAsync();
        _servidor.Salud = salud ?? (c => c == Color.Green && _servidor.Activo == Color.Green ? "HTTP 500" : null);
        var d = new Despliegue(App.Nombre, B, Origen.Manual, DateTime.UtcNow);
        await Caso.EjecutarAsync((Opciones with { DrenajeSegundos = 10 }).Crear(), d, default);
        return d;
    }

    [Fact]
    public async Task Si_la_nueva_enferma_con_trafico_vuelve_a_la_anterior()
    {
        var d = await DesplegarUnaQueEnfermaAsync();
        Assert.Equal(Estado.Revertido, d.Estado);
        Assert.Contains("HTTP 500", d.Motivo);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
        Assert.Equal(["tráfico a Blue", "retirar Green", "aviso Revertido"], _servidor.Pasos[^3..]);
        Assert.Contains("excepción al conectar", _servidor.Log);
    }

    [Fact]
    public async Task Dos_fallos_sueltos_en_el_drenaje_no_hacen_volver_atras()
    {
        var pruebas = 0;
        // Los dos últimos del drenaje: no se da por buena hasta que vuelve a responder.
        var d = await DesplegarUnaQueEnfermaAsync(_ => _servidor.Activo == Color.Green && ++pruebas is 3 or 9 or 10 ? "HTTP 500" : null);
        Assert.Equal((Estado.Completado, (string?)null), (d.Estado, d.Motivo));
        Assert.Equal(11, pruebas);
        Assert.Equal([Color.Green], _servidor.Contenedores.Keys);
    }

    [Theory]
    [InlineData("anterior enferma")]
    [InlineData("proxy caído")]
    public async Task Si_no_se_puede_volver_atras_conserva_las_dos_y_avisa(string problema)
    {
        if (problema == "proxy caído")
            _servidor.AntesDeCambiar = () =>
            {
                if (_servidor.Activo == Color.Green)
                    throw new OperacionException(problema);
            };
        var d = await DesplegarUnaQueEnfermaAsync(c =>
        {
            if (_servidor.Activo != Color.Green)
                return null;
            if (c == Color.Green)
                return "HTTP 500";
            return problema == "anterior enferma" ? problema : null;
        });
        Assert.Equal(Estado.Completado, d.Estado);
        Assert.Contains(problema, d.Motivo);
        Assert.Equal(Color.Green, _servidor.Activo);
        Assert.Equal(2, _servidor.Contenedores.Count);
        Assert.Equal("aviso Completado", _servidor.Pasos[^1]);
    }

    [Theory]
    [InlineData(Color.Green)] // Se cayó antes de cambiar la ruta.
    [InlineData(Color.Blue)] // Se cayó después.
    public async Task Al_reiniciar_a_mitad_de_una_vuelta_atras_la_termina_y_no_repite_el_commit_malo(Color activo)
    {
        await ConBlueEnProduccionAsync();
        var d = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow);
        d.LlevarA(Estado.Revirtiendo, Color.Green);
        _servidor.Guardar(d);
        _servidor.Contenedores[Color.Green] = new(B, true);
        _servidor.Activo = activo;

        Assert.Null(await Recuperar.EjecutarAsync(App, default));
        Assert.Equal(Estado.Revertido, d.Estado);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task Al_reiniciar_con_la_activa_enferma_conserva_la_otra()
    {
        await ConBlueEnProduccionAsync();
        _servidor.Contenedores[Color.Green] = new(B, true);
        _servidor.Salud = c => c == Color.Blue ? "HTTP 500" : null;
        await Recuperar.EjecutarAsync(App, default);
        Assert.Equal(2, _servidor.Contenedores.Count);
    }

    [Fact]
    public async Task La_vigilancia_avisa_una_vez_al_caer_y_otra_al_volver()
    {
        var caso = new Vigilar(_servidor, _servidor, _servidor);
        await caso.ComprobarAsync(App, default); // Sin desplegar: nada que vigilar.
        await ConBlueEnProduccionAsync();
        foreach (var fallo in new[] { null, "x", null, "x", "x", "x", null, null })
        {
            _servidor.Salud = _ => fallo;
            await caso.ComprobarAsync(App, default);
        }
        Assert.Equal(["aviso caída", "aviso recuperada"], _servidor.Pasos.Where(p => p != "salud"));
    }

    [Fact]
    public void Un_despliegue_solo_se_revierte_despues_de_recibir_trafico()
    {
        var d = new Despliegue(App.Nombre, A, Origen.Manual, DateTime.UtcNow);
        d.LlevarA(Estado.Verificando, Color.Green);
        Assert.Throws<DominioException>(() => d.Avanzar(Estado.Revirtiendo));
        Assert.Throws<DominioException>(() => d.Terminar(Estado.Revertido, null, DateTime.UtcNow));
        d.Avanzar(Estado.CambiandoTrafico);
        d.Avanzar(Estado.Drenando);
        d.Avanzar(Estado.Revirtiendo);
        Assert.Throws<DominioException>(() => d.Avanzar(Estado.Drenando));
        d.Terminar(Estado.Revertido, null, DateTime.UtcNow);
        Assert.True(d.HaTerminado);
    }

    [Fact]
    public async Task Al_reiniciar_borra_lo_que_quedo_a_medias_y_lo_repite()
    {
        await ConBlueEnProduccionAsync();
        var d = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow);
        d.LlevarA(Estado.Verificando, Color.Green);
        _servidor.Guardar(d);
        _servidor.Contenedores[Color.Green] = new(B, true);

        var repetido = await Recuperar.EjecutarAsync(App, default);
        Assert.Equal(Estado.Cancelado, d.Estado);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
        Assert.Same(repetido, Assert.Single(_servidor.SinTerminar())); // Vuelve a la cola el mismo commit, y nada más.
        Assert.Equal((B, Origen.Webhook, Estado.EnCola), (repetido!.Sha, repetido.Origen, repetido.Estado));
    }

    [Fact]
    public async Task Al_reiniciar_un_push_que_llega_mientras_se_recupera_no_lo_pisa_el_interrumpido()
    {
        await ConBlueEnProduccionAsync();
        var interrumpido = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow).LlevarA(Estado.Construyendo, Color.Green);
        _servidor.Guardar(interrumpido);
        var cola = new Cola([App], _servidor, TimeProvider.System);
        var nuevo = cola.Encolar(App, C, Origen.Webhook);

        Assert.Null(await _servidor.CrearRecuperar(cola).EjecutarAsync(App, default));
        Assert.Equal((Estado.Cancelado, Estado.EnCola), (interrumpido.Estado, nuevo.Estado));
        Assert.Same(nuevo, await cola.LeerAsync(App, default).FirstAsync());
    }

    [Fact]
    public async Task Al_reiniciar_solo_repite_el_ultimo_que_se_pidio()
    {
        await ConBlueEnProduccionAsync();
        var enMarcha = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow).LlevarA(Estado.Construyendo, Color.Green);
        var enCola = new Despliegue(App.Nombre, C, Origen.Manual, DateTime.UtcNow.AddSeconds(1));
        var deOtra = new Despliegue("otra", C, Origen.Manual, DateTime.UtcNow);
        foreach (var d in new[] { enCola, enMarcha, deOtra })
            _servidor.Guardar(d);

        var repetido = await Recuperar.EjecutarAsync(App, default);
        Assert.Equal((C, Origen.Manual), (repetido!.Sha, repetido.Origen));
        Assert.Equal((Estado.Cancelado, Estado.Cancelado, Estado.EnCola), (enMarcha.Estado, enCola.Estado, deOtra.Estado));
    }

    [Fact]
    public async Task Al_reiniciar_tras_el_cambio_de_trafico_da_por_bueno_el_despliegue()
    {
        await ConBlueEnProduccionAsync();
        var d = new Despliegue(App.Nombre, B, Origen.Webhook, DateTime.UtcNow);
        d.LlevarA(Estado.Drenando, Color.Green);
        _servidor.Guardar(d);
        _servidor.Contenedores[Color.Green] = new(B, true);
        _servidor.Activo = Color.Green;

        Assert.Null(await Recuperar.EjecutarAsync(App, default));
        Assert.Equal(Estado.Completado, d.Estado);
        Assert.Equal([Color.Green], _servidor.Contenedores.Keys);
    }

    [Fact]
    public async Task Al_reiniciar_devuelve_la_ruta_si_el_proxy_la_ha_perdido()
    {
        await ConBlueEnProduccionAsync();
        _servidor.Activo = null;
        await Recuperar.EjecutarAsync(App, default);
        Assert.Equal(Color.Blue, _servidor.Activo);
        Assert.Equal([Color.Blue], _servidor.Contenedores.Keys);
    }

    private async Task<Despliegue> DesplegarEsperandoAsync(CommitSha sha, Origen origen = Origen.Webhook)
    {
        var d = new Despliegue(App.Nombre, sha, origen, DateTime.UtcNow);
        await Caso.EjecutarAsync((Opciones with { EsperarTests = true, TokenGit = "x" }).Crear(), d, default);
        return d;
    }

    [Fact]
    public async Task Espera_a_los_tests_antes_de_construir()
    {
        _servidor.Punta = A;
        var respuestas = new Queue<ResultadoTests>([
            new(EstadoTests.SinEmpezar),
            new(EstadoTests.EnMarcha, "CI"),
            new(EstadoTests.Superados),
        ]);
        _servidor.Tests = () =>
        {
            Assert.Empty(_servidor.Pasos);
            return respuestas.Dequeue();
        };
        Assert.Equal(Estado.Completado, (await DesplegarEsperandoAsync(A)).Estado);
        Assert.Equal([Estado.EsperandoTests, Estado.Construyendo, Estado.Completado], _servidor.Publicados);
    }

    [Theory]
    [InlineData(EstadoTests.Fallidos, "no han pasado: CI")]
    [InlineData(EstadoTests.EnMarcha, "no han terminado en 20 minutos: CI")]
    [InlineData(EstadoTests.SinEmpezar, "no ha aparecido ningún test")]
    public async Task Sin_tests_superados_no_construye(EstadoTests estado, string motivo)
    {
        _servidor.Punta = A;
        _servidor.Tests = () => new(estado, "CI");
        var d = await DesplegarEsperandoAsync(A);
        Assert.Equal(Estado.Fallido, d.Estado);
        Assert.Contains(motivo, d.Motivo);
        Assert.Equal(["aviso Fallido"], _servidor.Pasos);
        Assert.Equal([Estado.EsperandoTests, Estado.Fallido], _servidor.Publicados);
    }

    [Fact]
    public async Task Si_la_rama_avanza_mientras_espera_abandona_el_commit()
    {
        _servidor.Punta = A;
        _servidor.Tests = () =>
        {
            _servidor.Punta = B;
            return new(EstadoTests.EnMarcha, "CI");
        };
        Assert.Equal(Estado.Cancelado, (await DesplegarEsperandoAsync(A)).Estado);
        Assert.Empty(_servidor.Pasos);
        Assert.Equal([Estado.EsperandoTests, Estado.Cancelado], _servidor.Publicados); // No se queda pendiente para siempre.
    }

    [Fact]
    public async Task A_mano_no_espera_a_los_tests() =>
        Assert.Equal(Estado.Completado, (await DesplegarEsperandoAsync(A, Origen.Manual)).Estado);

    [Fact]
    public async Task Un_webhook_repetido_no_cambia_el_estado_publicado()
    {
        await ConBlueEnProduccionAsync();
        _servidor.Punta = A;
        _servidor.Publicados.Clear();
        Assert.Equal(Estado.Cancelado, (await DesplegarEsperandoAsync(A)).Estado);
        Assert.Empty(_servidor.Publicados);
    }

    private async Task<Despliegue> DesplegarConMigracionAsync(CommitSha sha, Origen origen = Origen.Webhook)
    {
        var d = new Despliegue(App.Nombre, sha, origen, DateTime.UtcNow);
        await Caso.EjecutarAsync(
            (
                Opciones with
                {
                    ComandoMigracion = ["--migrar"],
                    Variables = new Dictionary<string, string> { ["A"] = "local" },
                }
            ).Crear(),
            d,
            default
        );
        return d;
    }

    [Fact]
    public async Task Migra_despues_de_construir_y_antes_de_arrancar_con_las_mismas_variables()
    {
        _servidor.Punta = A;
        _servidor.Externas = () => new() { ["A"] = "externa", ["B"] = "secreto" };
        Assert.Equal(Estado.Completado, (await DesplegarConMigracionAsync(A)).Estado);
        Assert.Equal(["construir", "migrar", "arrancar Blue"], _servidor.Pasos[..3]);
        Assert.Equal(("local", "secreto"), (_servidor.VariablesUsadas["A"], _servidor.VariablesUsadas["B"]));
        Assert.DoesNotContain("secreto", _servidor.Log);
    }

    [Theory]
    [InlineData("migración")]
    [InlineData("AppConfig")]
    [InlineData("nombre")]
    public async Task Si_falla_la_migracion_o_AppConfig_no_arranca_nada(string fallo)
    {
        await ConBlueEnProduccionAsync();
        _servidor.Punta = B;
        if (fallo == "migración")
            _servidor.AlMigrar = () => throw new OperacionException(fallo);
        if (fallo == "AppConfig")
            _servidor.Externas = () => throw new OperacionException(fallo);
        if (fallo == "nombre")
            _servidor.Externas = () => new() { ["no válido"] = "x" };
        var d = await DesplegarConMigracionAsync(B);
        Assert.Equal(Estado.Fallido, d.Estado);
        Assert.Contains(fallo, d.Motivo);
        Assert.DoesNotContain("arrancar Green", _servidor.Pasos);
        Assert.Equal((Color.Blue, 1), (_servidor.Activo!.Value, _servidor.Contenedores.Count));
    }

    [Fact]
    public async Task A_mano_solo_migra_si_es_la_punta_de_la_rama()
    {
        _servidor.Punta = B;
        await DesplegarConMigracionAsync(A, Origen.Manual);
        Assert.DoesNotContain("migrar", _servidor.Pasos);
        await DesplegarConMigracionAsync(B, Origen.Manual);
        Assert.Contains("migrar", _servidor.Pasos);
    }

    [Fact]
    public async Task Los_builds_esperan_su_turno_y_lo_liberan()
    {
        using var turnos = new TurnosBuild(1);
        var esperas = 0;
        var primero = await turnos.OcuparAsync(() => esperas++, default);
        var segundo = turnos.OcuparAsync(() => esperas++, default);
        Assert.False(segundo.IsCompleted);
        primero.Dispose();
        (await segundo).Dispose();
        (await turnos.OcuparAsync(() => esperas++, default)).Dispose();
        Assert.Equal(1, esperas);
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
        foreach (
            var mala in new[]
            {
                Opciones with
                {
                    Nombre = "Mi App",
                },
                Opciones with
                {
                    Repositorio = "tienda",
                },
                Opciones with
                {
                    Rama = "--upload-pack=x",
                },
                Opciones with
                {
                    Url = "ext::sh -c id",
                },
                Opciones with
                {
                    Dominios = [],
                },
                Opciones with
                {
                    PuertoBlue = 8081,
                    PuertoGreen = 8081,
                },
                Opciones with
                {
                    RutaSalud = "health",
                },
                Opciones with
                {
                    MemoriaMb = 0,
                },
                Opciones with
                {
                    AppConfigUrl = "https://x",
                },
                Opciones with
                {
                    AppConfigUrl = "ftp://x",
                    AppConfigKey = "k",
                },
                Opciones with
                {
                    EsperarTests = true,
                },
                Opciones with
                {
                    PublicarEstado = true,
                },
                Opciones with
                {
                    Cpus = 0,
                },
                Opciones with
                {
                    Capacidades = ["SYS_ADMIN"],
                },
                Opciones with
                {
                    Capacidades = ["ALL"],
                },
                Opciones with
                {
                    Variables = new Dictionary<string, string> { ["DOCKER_HOST"] = "x" },
                },
            }
        )
            Assert.Throws<DominioException>(() => mala.Crear());
    }

    [Fact]
    public void El_formato_de_github_no_sale_de_su_adaptador()
    {
        Assert.DoesNotContain(typeof(Desplegar).Assembly.GetReferencedAssemblies(), a =>
            a.Name is "System.Text.Json" or "System.Security.Cryptography"
        );
        Assert.DoesNotContain(typeof(Desplegar).Assembly.GetTypes(), t => t.Name.Contains("GitHub") || t.Name.Contains("Webhook"));
    }

    [Fact]
    public void El_dominio_y_los_casos_de_uso_no_dependen_de_adaptadores()
    {
        Assert.All(typeof(Aplicacion).Assembly.GetReferencedAssemblies(), a => Assert.StartsWith("System.", a.Name));
        Assert.All(typeof(Desplegar).Assembly.GetReferencedAssemblies().Where(a => !a.Name!.StartsWith("System.")), a =>
            Assert.Contains(a.Name, new[] { "ZeroDeployer.Domain", "Microsoft.Extensions.Logging.Abstractions" })
        );
    }
}

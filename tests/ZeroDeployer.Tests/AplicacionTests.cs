using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using ZeroDeployer.Api;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class AplicacionTests
{
    private static IReadOnlyList<Aplicacion> Leer(string json) =>
        OpcionesAplicacion.Leer(new ConfigurationBuilder().AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json))).Build());

    private const string Completo = """
        {
          "Aplicaciones": [
            {
              "Nombre": "tienda",
              "Repositorio": "ofm/tienda",
              "Url": "https://git.example.com/tienda.git",
              "TokenGit": "token-secreto",
              "Rama": "produccion",
              "EsperarTests": true,
              "TestsTimeoutMinutos": 21,
              "TestsIntervaloSegundos": 16,
              "PublicarEstado": true,
              "Dockerfile": "docker/Dockerfile",
              "Dominios": [ "tienda.example.com", "www.example.com" ],
              "PuertoInterno": 3000,
              "PuertoBlue": 8081,
              "PuertoGreen": 8082,
              "RutaSalud": "/vivo",
              "SaludIntervaloSegundos": 3,
              "SaludTimeoutSegundos": 31,
              "DrenajeSegundos": 32,
              "ParadaSegundos": 33,
              "BuildTimeoutMinutos": 17,
              "MemoriaMb": 256,
              "Cpus": 0.5,
              "Capacidades": [ "SETUID", "SETGID" ],
              "Redes": [ "red_a", "red_b" ],
              "Variables": { "ConnectionStrings__Bd": "Password=clave-secreta;x", "VACIA": "", "Lista__0": "a:b" },
              "AppConfigUrl": "https://config.example.com",
              "AppConfigKey": "key-secreta",
              "ComandoMigracion": [ "node", "migrar.js" ],
              "MigracionTimeoutMinutos": 11
            },
            { "Nombre": "minima", "Repositorio": "ofm/minima", "Dominios": [ "minima.example.com" ] }
          ]
        }
        """;

    [Fact]
    public void Lee_un_aplicaciones_json_con_todos_los_ajustes()
    {
        // Si se añade un ajuste, tiene que estar también aquí.
        Assert.All(typeof(OpcionesAplicacion).GetProperties(), p => Assert.Contains($"\"{p.Name}\":", Completo));
        var app = Leer(Completo)[0];

        Assert.Equal("tienda", app.Nombre);
        Assert.Equal(
            new OrigenCodigo("ofm/tienda", "https://git.example.com/tienda.git", "token-secreto", "produccion", "docker/Dockerfile"),
            app.Codigo
        );
        Assert.Equal(("https://git.example.com/tienda.git", false), (app.Codigo.UrlGit, app.Codigo.EnGitHub));
        Assert.Equal(["tienda.example.com", "www.example.com"], app.Dominios);
        Assert.Equal(new Puertos(3000, 8081, 8082), app.Puertos);
        Assert.Equal((8081, 8082), (app.Puertos.De(Color.Blue)!.Value, app.Puertos.De(Color.Green)!.Value));
        Assert.Equal(new Salud("/vivo", 3, 31), app.Salud);
        Assert.Equal(new IntegracionGitHub(EsperarTests: true, 21, 16, PublicarEstado: true), app.GitHub);
        Assert.Equal(new Plazos(BuildMinutos: 17, DrenajeSegundos: 32, ParadaSegundos: 33), app.Plazos);
        Assert.Equal((256, 0.5m), (app.Limites.MemoriaMb, app.Limites.Cpus));
        Assert.Equal(["SETUID", "SETGID"], app.Limites.Capacidades);
        Assert.Equal(["node", "migrar.js"], app.Migracion.Comando);
        Assert.Equal((true, 11), (app.Migracion.Hay, app.Migracion.TimeoutMinutos));
        Assert.Equal(["red_a", "red_b"], app.Redes);
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["ConnectionStrings__Bd"] = "Password=clave-secreta;x",
                ["VACIA"] = "",
                ["Lista__0"] = "a:b",
            },
            app.Entorno.Variables
        );
        Assert.Equal(("https://config.example.com", "key-secreta"), (app.Entorno.AppConfigUrl, app.Entorno.AppConfigKey));
    }

    [Fact]
    public void Lo_que_no_se_escribe_toma_su_valor_por_defecto()
    {
        var app = Leer(Completo)[1];

        Assert.Equal(new OrigenCodigo("ofm/minima", null, null, "main", "Dockerfile"), app.Codigo);
        Assert.Equal(("https://github.com/ofm/minima.git", true), (app.Codigo.UrlGit, app.Codigo.EnGitHub));
        Assert.Equal(new Puertos(8080, null, null), app.Puertos);
        Assert.Equal(new Salud("/health", 2, 30), app.Salud);
        Assert.Equal(new IntegracionGitHub(EsperarTests: false, 20, 15, PublicarEstado: false), app.GitHub);
        Assert.Equal(new Plazos(BuildMinutos: 15, DrenajeSegundos: 30, ParadaSegundos: 30), app.Plazos);
        Assert.Equal((512, 1m), (app.Limites.MemoriaMb, app.Limites.Cpus));
        Assert.Equal((false, 10), (app.Migracion.Hay, app.Migracion.TimeoutMinutos));
        Assert.Empty(app.Limites.Capacidades.Concat(app.Redes).Concat(app.Entorno.Variables.Keys));
        Assert.Equal((null, null), (app.Entorno.AppConfigUrl, app.Entorno.AppConfigKey));
    }

    [Fact]
    public void Imprimirla_no_muestra_secretos()
    {
        var opciones = Ejemplos.Tienda with
        {
            Url = "https://usuario:secreto@git.example.com/tienda.git",
            TokenGit = "secreto",
            AppConfigUrl = "https://config.example.com",
            AppConfigKey = "secreto",
            Variables = new Dictionary<string, string> { ["CLAVE"] = "secreto" },
        };
        var app = opciones.Crear();
        // Cada parte también: se puede escribir por separado.
        var partes = typeof(Aplicacion).GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => $"{p.GetValue(app)}");
        Assert.All([$"{app}", $"{opciones}", .. partes], texto => Assert.DoesNotContain("secreto", texto));
        Assert.Equal("Aplicación 'tienda'", app.ToString());
    }

    [Fact]
    public void Solo_se_consigue_una_comprobada()
    {
        Assert.Empty(typeof(Aplicacion).GetConstructors());
        // Tampoco cambiando una con "with".
        Assert.All(typeof(Aplicacion).GetProperties(), p => Assert.NotEqual(true, p.SetMethod?.IsPublic));
        Assert.Throws<DominioException>(() =>
            Ejemplos.Tienda.Crear().ConVariables(new Dictionary<string, string> { ["LD_PRELOAD"] = "x" })
        );
    }

    [Fact]
    public void Dos_no_comparten_nombre_dominio_ni_puerto()
    {
        var otra = Ejemplos.Tienda with { Nombre = "otra", Dominios = ["otra.example.com"] };
        var tienda = Ejemplos.Tienda with { PuertoBlue = 8081, PuertoGreen = 8082 };
        Exigir(tienda, otra, otra with { Nombre = "tercera", Dominios = ["x.example.com"] }); // Varias sin puertos no chocan.

        Assert.Equal("Dos aplicaciones comparten el nombre 'tienda'.", Error(tienda, otra with { Nombre = "tienda" }));
        Assert.Equal(
            "Dos aplicaciones comparten el dominio 'tienda.example.com'.",
            Error(tienda, otra with { Dominios = ["otra.example.com", "Tienda.Example.com"] })
        );
        Assert.Equal("Dos aplicaciones comparten el puerto '8082'.", Error(tienda, otra with { PuertoBlue = 8082 }));

        static void Exigir(params OpcionesAplicacion[] opciones) =>
            ConjuntoAplicaciones.ExigirDistintas([.. opciones.Select(o => o.Crear())]);
        static string Error(params OpcionesAplicacion[] opciones) => Assert.Throws<DominioException>(() => Exigir(opciones)).Message;
    }

    [Fact]
    public void El_servicio_no_arranca_sin_aplicaciones_ni_con_dos_iguales()
    {
        Assert.Contains("No hay ninguna aplicación", Assert.Throws<DominioException>(() => Leer("{}")).Message);
        const string una = """{ "Nombre": "a", "Repositorio": "ofm/a", "Dominios": [ "a.example.com" ] }""";
        Assert.Contains(
            "comparten el nombre 'a'",
            Assert.Throws<DominioException>(() => Leer($$"""{ "Aplicaciones": [ {{una}}, {{una}} ] }""")).Message
        );
    }
}

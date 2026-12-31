using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZeroDeployer.Api;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

/// <summary>El contrato con el panel, por los dos lados: el JSON que sale de aquí y los tipos que escribe web/src/tipos.ts.</summary>
public partial class RespuestasTests
{
    private static readonly CommitSha Sha = CommitSha.Crear(new('a', 40));
    private static readonly DateTime Ahora = new(2026, 1, 2, 3, 4, 5, 678, DateTimeKind.Utc);
    private static readonly JsonSerializerOptions Opciones = CrearOpciones();

    private static JsonSerializerOptions CrearOpciones()
    {
        var opciones = new JsonSerializerOptions(JsonSerializerDefaults.Web); // Las que usa ASP.NET Core.
        Json.Configurar(opciones);
        return opciones;
    }

    private const string DespliegueJson =
        """{"id":"1","aplicacion":"tienda","sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","origen":"Webhook","estado":"Fallido","color":"Green","motivo":"roto","creado":"2026-01-02T03:04:05.678Z","terminado":"2026-01-02T03:04:05.678Z","haTerminado":true}""";

    private static readonly Despliegue Fallido = Despliegue.Restaurar(
        "1",
        "tienda",
        Sha,
        Origen.Webhook,
        Estado.Fallido,
        Color.Green,
        "roto",
        Ahora,
        Ahora
    );

    [Fact]
    public void El_json_de_un_despliegue()
    {
        Assert.Equal(DespliegueJson, JsonSerializer.Serialize(RespuestaDespliegue.De(Fallido), Opciones));
        var enCola = JsonSerializer.Serialize(RespuestaDespliegue.De(new("tienda", Sha, Origen.Manual, Ahora)), Opciones);
        Assert.EndsWith(
            ""","origen":"Manual","estado":"EnCola","color":null,"motivo":null,"creado":"2026-01-02T03:04:05.678Z","terminado":null,"haTerminado":false}""",
            enCola
        );
    }

    [Fact]
    public void El_json_de_una_aplicacion_no_lleva_secretos()
    {
        var app = (
            Ejemplos.Tienda with
            {
                TokenGit = "secreto",
                Variables = new Dictionary<string, string> { ["CLAVE"] = "secreto" },
                Cpus = 0.5m,
            }
        ).Crear();
        var estado = new EstadoAplicacion(
            app,
            Color.Green,
            [new(Color.Blue, null), new(Color.Green, new(Sha, true))],
            "HTTP 503",
            null,
            Fallido
        );

        const string esperado =
            """{"nombre":"tienda","repositorio":"ofm/tienda","rama":"main","rutaSalud":"/health","drenajeSegundos":30,"memoriaMb":512,"cpus":0.5,"esperarTests":false,"conMigracion":false,"enGitHub":true,"direcciones":["https://tienda.example.com"],"activo":"Green","colores":[{"color":"Blue","sha":null,"enMarcha":false},{"color":"Green","sha":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","enMarcha":true}],"fallo":"HTTP 503","error":null,"ultimo":"""
            + DespliegueJson
            + "}";
        Assert.Equal(esperado, JsonSerializer.Serialize(RespuestaAplicacion.De(estado, https: true), Opciones));
        Assert.Equal("http://tienda.example.com", RespuestaAplicacion.De(estado, https: false).Direcciones.Single());
    }

    [Fact]
    public void El_json_de_un_push() =>
        Assert.Equal(
            """{"mensaje":"Encolado.","despliegues":["1"]}""",
            JsonSerializer.Serialize(new RespuestaPush("Encolado.", ["1"]), Opciones)
        );

    private static readonly Dictionary<Type, string> TiposDelPanel = new()
    {
        [typeof(RespuestaAplicacion)] = "Aplicacion",
        [typeof(RespuestaColor)] = "EstadoColor",
        [typeof(RespuestaDespliegue)] = "Despliegue",
        [typeof(Color)] = "Color",
        [typeof(Estado)] = "Estado",
        [typeof(Origen)] = "Origen",
    };

    [Fact]
    public void Los_tipos_del_panel_coinciden_con_lo_que_se_responde()
    {
        var declarados = LeerTipos(File.ReadAllText(RutaDelRepositorio("web/src/tipos.ts")));
        var esperados = TiposDelPanel.ToDictionary(t => t.Value, t => t.Key.IsEnum ? Enum.GetNames(t.Key).ToHashSet() : Miembros(t.Key));
        Assert.Equal(esperados.Keys.Order(), declarados.Keys.Order());
        Assert.All(esperados, t => Assert.Equal(t.Value.Order(), declarados[t.Key].Order()));
    }

    /// <summary>«nombre: tipo» de cada propiedad, como se escribiría en TypeScript.</summary>
    private static HashSet<string> Miembros(Type respuesta)
    {
        var nulos = new NullabilityInfoContext();
        return respuesta
            .GetProperties()
            .Select(p =>
            {
                var admiteNulo = nulos.Create(p).ReadState == NullabilityState.Nullable;
                return $"{JsonNamingPolicy.CamelCase.ConvertName(p.Name)}: {TipoDelPanel(p.PropertyType)}{(admiteNulo ? " | null" : "")}";
            })
            .ToHashSet();
    }

    private static string TipoDelPanel(Type tipo)
    {
        tipo = Nullable.GetUnderlyingType(tipo) ?? tipo;
        if (TiposDelPanel.TryGetValue(tipo, out var nombre))
            return nombre;
        if (tipo == typeof(string) || tipo == typeof(DateTime))
            return "string";
        if (tipo == typeof(bool))
            return "boolean";
        if (tipo == typeof(int) || tipo == typeof(decimal))
            return "number";
        if (tipo.IsGenericType && tipo.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            return TipoDelPanel(tipo.GetGenericArguments()[0]) + "[]";
        throw new NotSupportedException($"No se sabe cómo escribe el panel un {tipo}.");
    }

    /// <summary>De una interfaz, sus propiedades; de una unión, sus valores.</summary>
    private static Dictionary<string, HashSet<string>> LeerTipos(string codigo)
    {
        codigo = Comentarios().Replace(codigo, "");
        var interfaces = Interfaz().Matches(codigo).Select(m => (m.Groups[1].Value, Partes(m.Groups[2].Value, ';')));
        var uniones = Union().Matches(codigo).Select(m => (m.Groups[1].Value, Partes(m.Groups[2].Value.Replace("'", ""), '|')));
        return interfaces.Concat(uniones).ToDictionary();

        static HashSet<string> Partes(string texto, char separador) =>
            texto.Split(separador, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet();
    }

    private static string RutaDelRepositorio(string relativa, [CallerFilePath] string esteFichero = "") =>
        Path.Combine(Path.GetDirectoryName(esteFichero)!, "../..", relativa);

    [GeneratedRegex(@"/\*.*?\*/|//[^\n]*", RegexOptions.Singleline)]
    private static partial Regex Comentarios();

    [GeneratedRegex(@"export interface (\w+) \{([^}]*)\}")]
    private static partial Regex Interfaz();

    [GeneratedRegex(@"export type (\w+) =([^;]*);")]
    private static partial Regex Union();
}

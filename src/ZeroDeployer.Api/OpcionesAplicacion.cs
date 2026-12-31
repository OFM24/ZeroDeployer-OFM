using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

/// <summary>
/// Una aplicación tal como se escribe en aplicaciones.json, sin comprobar. Sus nombres y sus valores por defecto son el
/// formato del fichero.
/// </summary>
public sealed record OpcionesAplicacion
{
    public string Nombre { get; init; } = "";
    public string Repositorio { get; init; } = "";
    public string? Url { get; init; }
    public string? TokenGit { get; init; }
    public string Rama { get; init; } = "main";
    public bool EsperarTests { get; init; }
    public int TestsTimeoutMinutos { get; init; } = 20;
    public int TestsIntervaloSegundos { get; init; } = 15;
    public bool PublicarEstado { get; init; }
    public string Dockerfile { get; init; } = "Dockerfile";
    public IReadOnlyList<string> Dominios { get; init; } = [];
    public int PuertoInterno { get; init; } = 8080;
    public int? PuertoBlue { get; init; }
    public int? PuertoGreen { get; init; }
    public string RutaSalud { get; init; } = "/health";
    public int SaludIntervaloSegundos { get; init; } = 2;
    public int SaludTimeoutSegundos { get; init; } = 30;
    public int DrenajeSegundos { get; init; } = 30;
    public int ParadaSegundos { get; init; } = 30;
    public int BuildTimeoutMinutos { get; init; } = 15;
    public int MemoriaMb { get; init; } = 512;
    public decimal Cpus { get; init; } = 1;
    public IReadOnlyList<string> Capacidades { get; init; } = [];
    public IReadOnlyList<string> Redes { get; init; } = [];
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>();
    public string? AppConfigUrl { get; init; }
    public string? AppConfigKey { get; init; }
    public IReadOnlyList<string> ComandoMigracion { get; init; } = [];
    public int MigracionTimeoutMinutos { get; init; } = 10;

    public Aplicacion Crear() =>
        Aplicacion.Crear(
            nombre: Nombre,
            codigo: new(Repositorio, Url, Token: TokenGit, Rama, Dockerfile),
            dominios: Dominios,
            puertos: new(PuertoInterno, PuertoBlue, PuertoGreen),
            salud: new(RutaSalud, SaludIntervaloSegundos, SaludTimeoutSegundos),
            gitHub: new(EsperarTests, TestsTimeoutMinutos, TestsIntervaloSegundos, PublicarEstado),
            plazos: new(BuildTimeoutMinutos, DrenajeSegundos, ParadaSegundos),
            limites: new(MemoriaMb, Cpus, Capacidades),
            migracion: new(ComandoMigracion, MigracionTimeoutMinutos),
            redes: Redes,
            entorno: new(Variables, AppConfigUrl, AppConfigKey)
        );

    /// <summary>Solo el nombre: lo demás incluye tokens y contraseñas.</summary>
    public override string ToString() => $"Aplicación '{Nombre}'";

    /// <summary>Las de la sección Aplicaciones, ya comprobadas.</summary>
    public static IReadOnlyList<Aplicacion> Leer(IConfiguration configuracion)
    {
        var opciones = configuracion.GetSection("Aplicaciones").Get<List<OpcionesAplicacion>>() ?? [];
        var aplicaciones = opciones.Select(o => o.Crear()).ToList();
        if (aplicaciones.Count == 0)
            throw new DominioException("No hay ninguna aplicación en aplicaciones.json.");
        ConjuntoAplicaciones.ExigirDistintas(aplicaciones);
        return aplicaciones;
    }
}

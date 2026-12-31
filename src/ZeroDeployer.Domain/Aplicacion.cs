using System.Text.RegularExpressions;

namespace ZeroDeployer.Domain;

/// <summary>
/// Aplicación que se despliega. La define quien administra el servidor; nada de esto sale del webhook. Si existe una, es válida:
/// solo se consigue con <see cref="Crear"/>.
/// </summary>
public sealed partial record Aplicacion
{
    // Las que Docker da por defecto y usan las imágenes que arrancan como root. Ninguna sirve para salir del contenedor.
    private static readonly string[] CapacidadesPermitidas =
    [
        "CHOWN",
        "DAC_OVERRIDE",
        "FOWNER",
        "KILL",
        "NET_BIND_SERVICE",
        "SETGID",
        "SETUID",
    ];

    private Aplicacion() { }

    public string Nombre { get; private init; } = null!;
    public OrigenCodigo Codigo { get; private init; } = null!;

    /// <summary>Por los que recibe tráfico.</summary>
    public IReadOnlyList<string> Dominios { get; private init; } = null!;
    public Puertos Puertos { get; private init; } = null!;
    public Salud Salud { get; private init; } = null!;
    public IntegracionGitHub GitHub { get; private init; } = null!;
    public Plazos Plazos { get; private init; } = null!;
    public Limites Limites { get; private init; } = null!;
    public Migracion Migracion { get; private init; } = null!;

    /// <summary>Redes de Docker adicionales, por ejemplo la de su base de datos.</summary>
    public IReadOnlyList<string> Redes { get; private init; } = null!;
    public Entorno Entorno { get; private init; } = null!;

    /// <exception cref="DominioException">Algún dato no es válido.</exception>
    public static Aplicacion Crear(
        string nombre,
        OrigenCodigo codigo,
        IReadOnlyList<string> dominios,
        Puertos puertos,
        Salud salud,
        IntegracionGitHub gitHub,
        Plazos plazos,
        Limites limites,
        Migracion migracion,
        IReadOnlyList<string> redes,
        Entorno entorno
    )
    {
        var app = new Aplicacion
        {
            Nombre = nombre,
            Codigo = codigo,
            Dominios = dominios,
            Puertos = puertos,
            Salud = salud,
            GitHub = gitHub,
            Plazos = plazos,
            Limites = limites,
            Migracion = migracion,
            Redes = redes,
            Entorno = entorno,
        };
        app.Validar();
        return app;
    }

    /// <summary>La misma con más variables. Si se repiten, ganan las suyas.</summary>
    public Aplicacion ConVariables(IReadOnlyDictionary<string, string> externas)
    {
        var propias = Entorno.Variables;
        var todas = externas.Where(v => !propias.ContainsKey(v.Key)).Concat(propias).ToDictionary();
        var app = this with { Entorno = Entorno with { Variables = todas } };
        app.Validar();
        return app;
    }

    /// <summary>Solo el nombre: lo demás incluye tokens y contraseñas, y esto puede acabar en un log.</summary>
    public override string ToString() => $"Aplicación '{Nombre}'";

    private void Validar()
    {
        Exigir(FormatoNombre().IsMatch(Nombre) && Nombre.Length <= 40, "Nombre: usa minúsculas, números y guiones (máximo 40)");
        ValidarCodigo();
        Exigir(
            Dominios.Count > 0 && Dominios.All(d => Uri.CheckHostName(d) == UriHostNameType.Dns),
            "Dominios: falta alguno o no es válido"
        );
        Exigir(new[] { Puertos.Interno, Puertos.Blue, Puertos.Green }.All(p => p is null or (> 0 and < 65536)), "Puerto fuera de rango");
        Exigir(
            Puertos.Blue is null || Puertos.Blue != Puertos.Green,
            "PuertoBlue y PuertoGreen deben ser distintos: los dos colores conviven"
        );
        Exigir(Salud.Ruta.StartsWith('/') && !Salud.Ruta.StartsWith("//"), "RutaSalud: debe empezar por /");
        ValidarTiempos();
        Exigir(
            !(GitHub.EsperarTests || GitHub.PublicarEstado) || Codigo.Token is { Length: > 0 },
            "EsperarTests y PublicarEstado necesitan TokenGit"
        );
        Exigir(Limites.MemoriaMb >= 16 && Limites.Cpus > 0, "MemoriaMb (mínimo 16) o Cpus no válido");
        Exigir(
            Limites.Capacidades.All(c => CapacidadesPermitidas.Contains(c)),
            "Capacidades: solo se admiten " + string.Join(", ", CapacidadesPermitidas)
        );
        ValidarEntorno();
    }

    private void ValidarCodigo()
    {
        Exigir(FormatoRepositorio().IsMatch(Codigo.Repositorio), "Repositorio: usa propietario/repositorio");
        Exigir(Uri.TryCreate(Codigo.UrlGit, UriKind.Absolute, out var url) && url.Scheme is "https" or "file", "Url: debe ser https");
        Exigir(FormatoRama().IsMatch(Codigo.Rama), "Rama no válida");
    }

    private void ValidarTiempos()
    {
        int[] positivos =
        [
            Salud.IntervaloSegundos,
            Salud.TimeoutSegundos,
            Plazos.BuildMinutos,
            Migracion.TimeoutMinutos,
            GitHub.TestsTimeoutMinutos,
            GitHub.TestsIntervaloSegundos,
        ];
        Exigir(positivos.All(t => t > 0) && Plazos.DrenajeSegundos >= 0 && Plazos.ParadaSegundos >= 0, "Tiempo no válido");
    }

    private void ValidarEntorno()
    {
        Exigir(
            string.IsNullOrEmpty(Entorno.AppConfigUrl) == string.IsNullOrEmpty(Entorno.AppConfigKey),
            "AppConfigUrl y AppConfigKey van juntas"
        );
        Exigir(string.IsNullOrEmpty(Entorno.AppConfigUrl) || EsHttp(Entorno.AppConfigUrl), "AppConfigUrl no válida");
        var malas = Entorno.Variables.Keys.Where(v => !EsVariableAdmitida(v)).ToList();
        Exigir(malas.Count == 0, "Variables: nombre no válido: " + string.Join(", ", malas));
    }

    private static bool EsHttp(string texto) => Uri.TryCreate(texto, UriKind.Absolute, out var url) && url.Scheme is "https" or "http";

    // Las de DOCKER_ y LD_ cambiarían el comportamiento del cliente de Docker que arranca el contenedor.
    private static bool EsVariableAdmitida(string nombre) =>
        FormatoVariable().IsMatch(nombre) && !nombre.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase) && !nombre.StartsWith("LD_");

    private void Exigir(bool condicion, string mensaje)
    {
        if (!condicion)
            throw new DominioException($"Aplicación '{Nombre}': {mensaje}.");
    }

    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex FormatoNombre();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*/[A-Za-z0-9_.-]+\z")]
    private static partial Regex FormatoRepositorio();

    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_./-]*\z")]
    private static partial Regex FormatoRama();

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")]
    private static partial Regex FormatoVariable();
}

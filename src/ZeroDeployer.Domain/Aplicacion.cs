using System.Text.RegularExpressions;

namespace ZeroDeployer.Domain;

/// <summary>Un dato incumple una regla del dominio.</summary>
public class DominioException(string mensaje) : Exception(mensaje);

public enum Color
{
    Blue = 1,
    Green = 2
}

public static class Colores
{
    public static Color Otro(this Color color) => color == Color.Blue ? Color.Green : Color.Blue;
}

/// <summary>Aplicación que se despliega. La define quien administra el servidor; nada de esto sale del webhook.</summary>
public sealed partial record Aplicacion
{
    public string Nombre { get; init; } = "";

    /// <summary>Como lo nombra GitHub: propietario/repositorio.</summary>
    public string Repositorio { get; init; } = "";

    /// <summary>De dónde se descarga. Por defecto, de GitHub.</summary>
    public string? Url { get; init; }

    /// <summary>Token de solo lectura para un repositorio privado.</summary>
    public string? TokenGit { get; init; }
    public string Rama { get; init; } = "main";

    /// <summary>Un push solo se despliega si pasan los tests de su commit. Lo pedido a mano no espera.</summary>
    public bool EsperarTests { get; init; }
    public int TestsTimeoutMinutos { get; init; } = 20;
    public int TestsIntervaloSegundos { get; init; } = 15;

    /// <summary>Muestra en cada commit cómo ha ido su despliegue.</summary>
    public bool PublicarEstado { get; init; }
    public string Dockerfile { get; init; } = "Dockerfile";

    /// <summary>Dominios por los que recibe tráfico.</summary>
    public IReadOnlyList<string> Dominios { get; init; } = [];

    /// <summary>Puerto en el que escucha dentro del contenedor.</summary>
    public int PuertoInterno { get; init; } = 8080;

    /// <summary>Opcionales: publican cada color en 127.0.0.1 para poder mirarlo desde el servidor. El tráfico no pasa por ellos.</summary>
    public int? PuertoBlue { get; init; }
    public int? PuertoGreen { get; init; }
    public string RutaSalud { get; init; } = "/health";
    public int SaludIntervaloSegundos { get; init; } = 2;
    public int SaludTimeoutSegundos { get; init; } = 30;

    /// <summary>Espera entre el cambio de tráfico y el SIGTERM a la versión antigua. Mientras dura, se puede volver a ella al instante.</summary>
    public int DrenajeSegundos { get; init; } = 30;

    /// <summary>Margen tras el SIGTERM antes de matar el proceso.</summary>
    public int ParadaSegundos { get; init; } = 30;
    public int BuildTimeoutMinutos { get; init; } = 15;

    /// <summary>Si la supera, el sistema mata el proceso y Docker lo reinicia. Durante un despliegue hay dos versiones, cada una con su límite.</summary>
    public int MemoriaMb { get; init; } = 512;
    public decimal Cpus { get; init; } = 1;

    /// <summary>Permisos de Linux que conserva el contenedor. Por defecto, ninguno: solo hacen falta si arranca como root y cambia de usuario.</summary>
    public IReadOnlyList<string> Capacidades { get; init; } = [];

    /// <summary>Redes de Docker adicionales, por ejemplo la de su base de datos.</summary>
    public IReadOnlyList<string> Redes { get; init; } = [];
    public IReadOnlyDictionary<string, string> Variables { get; init; } = new Dictionary<string, string>();

    /// <summary>De dónde salen más variables, que se leen en cada despliegue. Si se repiten, ganan las de <see cref="Variables"/>.</summary>
    public string? AppConfigUrl { get; init; }
    public string? AppConfigKey { get; init; }

    /// <summary>Se ejecuta con la imagen nueva antes de arrancarla. Vacío: no hay migraciones.</summary>
    public IReadOnlyList<string> ComandoMigracion { get; init; } = [];
    public int MigracionTimeoutMinutos { get; init; } = 10;

    // Las que Docker da por defecto y usan las imágenes que arrancan como root. Ninguna sirve para salir del contenedor.
    private static readonly string[] Permitidas = ["CHOWN", "DAC_OVERRIDE", "FOWNER", "KILL", "NET_BIND_SERVICE", "SETGID", "SETUID"];

    public string UrlGit => Url ?? $"https://github.com/{Repositorio}.git";
    public int? Puerto(Color color) => color == Color.Blue ? PuertoBlue : PuertoGreen;

    public Aplicacion Validar()
    {
        Exigir(FormatoNombre().IsMatch(Nombre) && Nombre.Length <= 40, "Nombre: usa minúsculas, números y guiones (máximo 40)");
        Exigir(FormatoRepositorio().IsMatch(Repositorio), "Repositorio: usa propietario/repositorio");
        Exigir(Uri.TryCreate(UrlGit, UriKind.Absolute, out var url) && url.Scheme is "https" or "file", "Url: debe ser https");
        Exigir(FormatoRama().IsMatch(Rama), "Rama no válida");
        Exigir(Dominios.Count > 0 && Dominios.All(d => Uri.CheckHostName(d) == UriHostNameType.Dns), "Dominios: falta alguno o no es válido");
        Exigir(new int?[] { PuertoInterno, PuertoBlue, PuertoGreen }.All(p => p is null or (> 0 and < 65536)), "Puerto fuera de rango");
        Exigir(PuertoBlue is null || PuertoBlue != PuertoGreen, "PuertoBlue y PuertoGreen deben ser distintos: los dos colores conviven");
        Exigir(RutaSalud.StartsWith('/') && !RutaSalud.StartsWith("//"), "RutaSalud: debe empezar por /");
        Exigir(SaludIntervaloSegundos > 0 && SaludTimeoutSegundos > 0 && BuildTimeoutMinutos > 0 && MigracionTimeoutMinutos > 0 && TestsTimeoutMinutos > 0 && TestsIntervaloSegundos > 0 && DrenajeSegundos >= 0 && ParadaSegundos >= 0, "Tiempo no válido");
        Exigir(!(EsperarTests || PublicarEstado) || TokenGit is { Length: > 0 }, "EsperarTests y PublicarEstado necesitan TokenGit");
        Exigir(MemoriaMb >= 16 && Cpus > 0, "MemoriaMb (mínimo 16) o Cpus no válido");
        Exigir(Capacidades.All(c => Permitidas.Contains(c)), "Capacidades: solo se admiten " + string.Join(", ", Permitidas));
        Exigir(string.IsNullOrEmpty(AppConfigUrl) == string.IsNullOrEmpty(AppConfigKey), "AppConfigUrl y AppConfigKey van juntas");
        Exigir(string.IsNullOrEmpty(AppConfigUrl) || (Uri.TryCreate(AppConfigUrl, UriKind.Absolute, out var config) && config.Scheme is "https" or "http"), "AppConfigUrl no válida");
        // Estas cambiarían el comportamiento del cliente de Docker que arranca el contenedor.
        Exigir(Variables.Keys.All(v => FormatoVariable().IsMatch(v) && !v.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase) && !v.StartsWith("LD_")),
            "Variables: nombre no válido: " + string.Join(", ", Variables.Keys.Where(v => !FormatoVariable().IsMatch(v) || v.StartsWith("DOCKER_", StringComparison.OrdinalIgnoreCase) || v.StartsWith("LD_"))));
        return this;
    }

    public Aplicacion ConVariables(IReadOnlyDictionary<string, string> externas) =>
        (this with { Variables = externas.Where(v => !Variables.ContainsKey(v.Key)).Concat(Variables).ToDictionary() }).Validar();

    private void Exigir(bool condicion, string mensaje)
    {
        if (!condicion) throw new DominioException($"Aplicación '{Nombre}': {mensaje}.");
    }

    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")] private static partial Regex FormatoNombre();
    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]*/[A-Za-z0-9_.-]+\z")] private static partial Regex FormatoRepositorio();
    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_./-]*\z")] private static partial Regex FormatoRama();
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*\z")] private static partial Regex FormatoVariable();
}

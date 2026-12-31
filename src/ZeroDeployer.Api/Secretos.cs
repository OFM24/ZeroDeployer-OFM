using System.Text.RegularExpressions;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

/// <summary>
/// Sustituye ${NOMBRE} por la variable de entorno del deployer, para que aplicaciones.json no lleve secretos. $${ se queda
/// en ${.
/// </summary>
public static partial class Secretos
{
    public static void Resolver(IConfigurationManager configuracion, string seccion, Func<string, string?> leer)
    {
        var resueltos = configuracion
            .GetSection(seccion)
            .AsEnumerable()
            .Where(v => v.Value?.Contains("${") == true)
            .ToDictionary(v => v.Key, v => (string?)Resolver(v.Value!, v.Key, leer));
        if (resueltos.Count > 0)
            configuracion.AddInMemoryCollection(resueltos);
    }

    private static string Resolver(string texto, string donde, Func<string, string?> leer) =>
        Referencia()
            .Replace(texto, r =>
                r.Value.StartsWith("$$")
                    ? "${"
                    : leer(r.Groups[1].Value) ?? throw new DominioException($"Falta {r.Groups[1].Value} en .env: la usa {donde}.")
            );

    [GeneratedRegex(@"\$\$\{|\$\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    private static partial Regex Referencia();
}

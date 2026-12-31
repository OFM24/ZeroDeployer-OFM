using System.Text.RegularExpressions;

namespace ZeroDeployer.Domain;

/// <summary>
/// Identificador completo de un commit. Si existe uno, es válido: se puede usar sin más comprobaciones en una orden de git o
/// en el nombre de una imagen.
/// </summary>
public sealed partial record CommitSha
{
    public string Valor { get; }
    public string Corto => Valor[..8];

    private CommitSha(string valor) => Valor = valor;

    public static CommitSha Crear(string? texto) =>
        texto is not null && Formato().IsMatch(texto)
            ? new(texto)
            : throw new DominioException(
                "El commit debe ser un SHA completo en minúsculas: 40 caracteres, o 64 si el repositorio usa SHA-256."
            );

    public override string ToString() => Valor;

    [GeneratedRegex(@"\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z")]
    private static partial Regex Formato();
}

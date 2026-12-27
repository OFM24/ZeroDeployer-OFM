using System.Text.RegularExpressions;

namespace ZeroDeployer.Domain;

/// <summary>Identificador completo de un commit. Si existe uno, es válido: se puede usar sin más comprobaciones en una orden de git o en el nombre de una imagen.</summary>
public sealed partial record CommitSha
{
    public string Valor { get; }
    public string Corto => Valor[..8];

    private CommitSha(string valor) => Valor = valor;

    public static CommitSha Crear(string? texto) =>
        texto is not null && Formato().IsMatch(texto) ? new(texto) : throw new DominioException("El commit debe ser un SHA completo de 40 caracteres en minúsculas.");

    public override string ToString() => Valor;

    [GeneratedRegex(@"\A[0-9a-f]{40}\z")] private static partial Regex Formato();
}

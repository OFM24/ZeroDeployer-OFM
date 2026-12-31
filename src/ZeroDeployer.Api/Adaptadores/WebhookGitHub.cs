using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

public enum ResultadoWebhook
{
    FirmaNoValida,
    ContenidoNoValido,
    Ignorado,
    Encolado,
}

public sealed record RespuestaWebhook(ResultadoWebhook Resultado, string Mensaje, IReadOnlyList<Despliegue> Despliegues);

/// <summary>
/// Adaptador de entrada: todo lo que es propio de GitHub (firma, eventos y formato) se queda aquí. Del contenido solo se
/// usan repositorio, rama y commit, y solo tras validar la firma.
/// </summary>
public class WebhookGitHub(SolicitarDespliegue solicitar, string secreto)
{
    private const string PrefijoFirma = "sha256=";
    private const string PrefijoRama = "refs/heads/";
    private readonly byte[] _secreto = Encoding.UTF8.GetBytes(secreto);

    public RespuestaWebhook Recibir(ReadOnlySpan<byte> cuerpo, string? firma, string? evento)
    {
        if (!FirmaValida(cuerpo, firma))
            return new(ResultadoWebhook.FirmaNoValida, "Firma no válida.", []);
        if (evento != "push")
            return new(ResultadoWebhook.Ignorado, $"Evento '{evento}' ignorado.", []);
        string repositorio,
            referencia;
        CommitSha sha;
        try
        {
            var lector = new Utf8JsonReader(cuerpo);
            using var json = JsonDocument.ParseValue(ref lector);
            repositorio = json.RootElement.GetProperty("repository").GetProperty("full_name").GetString() ?? "";
            referencia = json.RootElement.GetProperty("ref").GetString() ?? "";
            sha = CommitSha.Crear(json.RootElement.GetProperty("after").GetString());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or DominioException)
        {
            return new(
                ResultadoWebhook.ContenidoNoValido,
                "El contenido no es un push de GitHub. Configura el webhook con el tipo application/json.",
                []
            );
        }
        // Al borrar una rama, GitHub envía un commit todo a ceros.
        if (sha.Valor.All(c => c == '0'))
            return new(ResultadoWebhook.Ignorado, "Rama borrada: nada que desplegar.", []);
        var despliegues = referencia.StartsWith(PrefijoRama, StringComparison.Ordinal)
            ? solicitar.PorPush(repositorio, referencia[PrefijoRama.Length..], sha)
            : [];
        return despliegues.Count > 0
            ? new(ResultadoWebhook.Encolado, "Encolado.", despliegues)
            : new(ResultadoWebhook.Ignorado, "Ninguna aplicación usa esa rama.", []);
    }

    private bool FirmaValida(ReadOnlySpan<byte> cuerpo, string? firma)
    {
        if (firma?.StartsWith(PrefijoFirma, StringComparison.Ordinal) != true || firma.Length != PrefijoFirma.Length + 64)
            return false;
        byte[] recibida;
        try
        {
            recibida = Convert.FromHexString(firma[PrefijoFirma.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }
        // Tiempo constante: comparar normal permitiría adivinar la firma byte a byte.
        return CryptographicOperations.FixedTimeEquals(recibida, HMACSHA256.HashData(_secreto, cuerpo));
    }
}

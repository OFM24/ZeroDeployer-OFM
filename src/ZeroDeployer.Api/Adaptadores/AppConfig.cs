using System.Net;
using System.Text.Json;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>
/// Lee la configuración de AppConfig-OFM como variables de entorno. Los flags no: cambian sin desplegar, así que cada
/// aplicación los lee por su cuenta.
/// </summary>
public class AppConfig(HttpClient http) : IVariables
{
    public async Task<IReadOnlyDictionary<string, string>> ObtenerAsync(Aplicacion app, CancellationToken ct)
    {
        var variables = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(app.Entorno.AppConfigUrl))
            return variables;
        try
        {
            using var peticion = new HttpRequestMessage(HttpMethod.Get, app.Entorno.AppConfigUrl.TrimEnd('/') + "/api/v1/config");
            peticion.Headers.Add("X-Api-Key", app.Entorno.AppConfigKey);
            using var respuesta = await http.SendAsync(peticion, ct);
            if (respuesta.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new OperacionException("AppConfig ha rechazado AppConfigKey.");
            if (!respuesta.IsSuccessStatusCode)
                throw new OperacionException($"AppConfig ha respondido {(int)respuesta.StatusCode}.");
            using var json = JsonDocument.Parse(await respuesta.Content.ReadAsStringAsync(ct));
            foreach (var valor in json.RootElement.GetProperty("valores").EnumerateObject())
                Aplanar(valor.Name, valor.Value, variables);
            return variables;
        }
        // Sin el detalle: el de un JSON mal formado podría incluir parte de un secreto.
        catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new OperacionException("AppConfig no responde.", ex);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new OperacionException("AppConfig ha respondido algo que no es una configuración.", ex);
        }
    }

    // En las variables de entorno, .NET separa los niveles con "__".
    private static void Aplanar(string clave, JsonElement valor, Dictionary<string, string> destino)
    {
        switch (valor.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var hijo in valor.EnumerateObject())
                    Aplanar($"{clave}__{hijo.Name}", hijo.Value, destino);
                break;
            case JsonValueKind.Array:
                var i = 0;
                foreach (var hijo in valor.EnumerateArray())
                    Aplanar($"{clave}__{i++}", hijo, destino);
                break;
            case JsonValueKind.Null:
                break;
            default:
                destino[clave.Replace(":", "__")] = valor.ValueKind == JsonValueKind.String ? valor.GetString()! : valor.GetRawText();
                break;
        }
    }
}

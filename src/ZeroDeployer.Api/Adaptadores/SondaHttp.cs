using System.Net;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

public class SondaHttp(HttpClient http) : ISondaSalud
{
    public async Task<string?> ProbarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        try
        {
            using var respuesta = await http.GetAsync(
                $"http://{Docker.Nombre(app, color)}:{app.Puertos.Interno}{app.Salud.Ruta}",
                HttpCompletionOption.ResponseHeadersRead,
                ct
            );
            return respuesta.StatusCode == HttpStatusCode.OK ? null : $"HTTP {(int)respuesta.StatusCode}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return ex is HttpRequestException ? "no acepta conexiones" : "no responde a tiempo";
        }
    }
}

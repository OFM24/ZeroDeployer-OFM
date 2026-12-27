using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>Webhook y Telegram, los que estén configurados. Los logs no se envían: pueden contener secretos.</summary>
public class Avisos(HttpClient http, IOptions<Opciones> opciones, ILogger<Avisos> log) : IAvisos
{
    public async Task AvisarFalloAsync(Despliegue d, string detalle)
    {
        var avisos = opciones.Value.Avisos;
        if (avisos.Webhook is { Length: > 0 } webhook)
            await EnviarAsync("webhook", webhook, new { d.Id, d.Aplicacion, Sha = d.Sha.Valor, Estado = d.Estado.ToString(), Motivo = detalle, d.Creado, d.Terminado });
        if (avisos is { TelegramToken.Length: > 0, TelegramChat.Length: > 0 })
            await EnviarAsync("Telegram", $"https://api.telegram.org/bot{avisos.TelegramToken}/sendMessage",
                new { chat_id = avisos.TelegramChat, text = $"❌ {d.Aplicacion}: ha fallado el despliegue de {d.Sha.Corto}.\n{detalle}\nLa versión anterior no se ha tocado.\nId: {d.Id}" });
    }

    private async Task EnviarAsync(string canal, string url, object cuerpo)
    {
        try
        {
            using var respuesta = await http.PostAsJsonAsync(url, cuerpo);
            if (!respuesta.IsSuccessStatusCode) log.LogWarning("El aviso por {Canal} ha recibido un {Estado}", canal, (int)respuesta.StatusCode);
        }
        // Sin la excepción completa: podría incluir la URL, que lleva el token de Telegram.
        catch (Exception ex) { log.LogWarning("No se ha podido avisar por {Canal}: {Error}", canal, ex.GetType().Name); }
    }
}

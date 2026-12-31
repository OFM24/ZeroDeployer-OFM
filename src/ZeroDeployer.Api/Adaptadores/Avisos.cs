using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>Webhook y Telegram, los que estén configurados. Los logs no se envían: pueden contener secretos.</summary>
public class Avisos(HttpClient http, IOptions<Opciones> opciones, ILogger<Avisos> log) : IAvisos
{
    public Task AvisarAsync(Despliegue d)
    {
        if (d is { Estado: Estado.Completado, Motivo: null } && !opciones.Value.Avisos.Correctos)
            return Task.CompletedTask;
        var titular = d switch
        {
            { Estado: Estado.Completado, Motivo: null } => $"✅ {d.Aplicacion}: {d.Sha.Corto} ya está en producción.",
            { Estado: Estado.Completado } => $"⚠️ {d.Aplicacion}: {d.Sha.Corto} está en producción, pero hay algo que revisar.",
            { Estado: Estado.Revertido } =>
                $"↩️ {d.Aplicacion}: {d.Sha.Corto} ha fallado en producción. Vuelve a atender la versión anterior.",
            _ => $"❌ {d.Aplicacion}: ha fallado el despliegue de {d.Sha.Corto}. La versión anterior no se ha tocado.",
        };
        return DifundirAsync(
            new
            {
                d.Id,
                d.Aplicacion,
                Sha = d.Sha.Valor,
                Estado = d.Estado.ToString(),
                d.Motivo,
                d.Creado,
                d.Terminado,
            },
            string.Join('\n', new[] { titular, d.Motivo, $"Id: {d.Id}" }.OfType<string>())
        );
    }

    public Task AvisarSaludAsync(Aplicacion app, string? fallo)
    {
        var (estado, texto) = fallo is null
            ? ("Recuperada", $"✅ {app.Nombre}: vuelve a responder.")
            : ("Caida", $"🔥 {app.Nombre}: la versión en producción no está sana.\n{fallo}");
        return DifundirAsync(
            new
            {
                Aplicacion = app.Nombre,
                Estado = estado,
                Motivo = fallo,
            },
            texto
        );
    }

    private async Task DifundirAsync(object datos, string texto)
    {
        var avisos = opciones.Value.Avisos;
        if (avisos.Webhook is { Length: > 0 } webhook)
            await EnviarAsync("webhook", webhook, datos);
        if (avisos is { TelegramToken.Length: > 0, TelegramChat.Length: > 0 })
            await EnviarAsync(
                "Telegram",
                $"https://api.telegram.org/bot{avisos.TelegramToken}/sendMessage",
                new { chat_id = avisos.TelegramChat, text = texto }
            );
    }

    private async Task EnviarAsync(string canal, string url, object cuerpo)
    {
        try
        {
            using var respuesta = await http.PostAsJsonAsync(url, cuerpo);
            if (!respuesta.IsSuccessStatusCode)
                log.LogWarning("El aviso por {Canal} ha recibido un {Estado}", canal, (int)respuesta.StatusCode);
        }
        // Sin la excepción completa: podría incluir la URL, que lleva el token de Telegram.
        catch (Exception ex)
        {
            log.LogWarning("No se ha podido avisar por {Canal}: {Error}", canal, ex.GetType().Name);
        }
    }
}

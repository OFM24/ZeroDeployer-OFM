using System.ComponentModel.DataAnnotations;

namespace ZeroDeployer.Api;

public class Opciones
{
    /// <summary>El mismo que se escribe en el webhook de GitHub.</summary>
    [Required, MinLength(32)]
    public string SecretoWebhook { get; set; } = "";

    /// <summary>Para la API de consulta y despliegue manual.</summary>
    [Required, MinLength(32)]
    public string TokenApi { get; set; } = "";
    public string Datos { get; set; } = "/datos";

    /// <summary>Socket de la API de administración de Caddy.</summary>
    public string SocketCaddy { get; set; } = "/run/caddy/admin.sock";

    /// <summary>Con true, Caddy atiende en 443 y obtiene los certificados. Con false, solo HTTP en el 80.</summary>
    public bool Https { get; set; } = true;

    /// <summary>Dominio en el que el proxy publica /webhooks/github. Vacío: no se publica.</summary>
    public string? Dominio { get; set; }

    /// <summary>Red de Docker que comparten el proxy, este servicio y las aplicaciones.</summary>
    public string Red { get; set; } = "zerodeployer";

    /// <summary>Otra solo para GitHub Enterprise o pruebas. Tiene que acabar en /.</summary>
    [Url]
    public string ApiGitHub { get; set; } = "https://api.github.com/";
    public int ImagenesConservadas { get; set; } = 5;

    /// <summary>Por aplicación, con sus logs.</summary>
    [Range(1, 10000)]
    public int DesplieguesConservados { get; set; } = 50;

    /// <summary>Entre todas las aplicaciones.</summary>
    [Range(1, 100)]
    public int BuildsSimultaneos { get; set; } = 1;

    /// <summary>Tamaño máximo de la caché de build, que es de todo el servidor. Con 0 no se limpia.</summary>
    [Range(0, 100000)]
    public int CacheBuildGb { get; set; } = 10;

    /// <summary>Cada cuánto se comprueba la versión que está en producción.</summary>
    [Range(1, 3600)]
    public int VigilanciaSegundos { get; set; } = 30;
    public OpcionesAvisos Avisos { get; set; } = new();
}

public class OpcionesAvisos
{
    /// <summary>Con false solo se avisa de los problemas.</summary>
    public bool Correctos { get; set; } = true;

    /// <summary>Recibe un POST con JSON.</summary>
    public string? Webhook { get; set; }
    public string? TelegramToken { get; set; }
    public string? TelegramChat { get; set; }
}

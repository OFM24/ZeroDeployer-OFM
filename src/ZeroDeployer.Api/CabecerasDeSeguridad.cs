namespace ZeroDeployer.Api;

public static class CabecerasDeSeguridad
{
    // Los logs que muestra el panel los escriben las aplicaciones: aunque uno colara HTML, no podría ejecutar nada.
    private static readonly string Politica = string.Join(
        "; ",
        "default-src 'none'",
        "script-src 'self'",
        "style-src 'self'",
        "img-src 'self'",
        "font-src 'self'",
        "connect-src 'self'",
        "base-uri 'none'",
        "form-action 'none'",
        "frame-ancestors 'none'"
    );

    public static void UsarCabecerasDeSeguridad(this WebApplication app) =>
        app.Use(
            (http, siguiente) =>
            {
                var cabeceras = http.Response.Headers;
                cabeceras.ContentSecurityPolicy = Politica;
                cabeceras.XContentTypeOptions = "nosniff";
                cabeceras["Referrer-Policy"] = "no-referrer";
                cabeceras.CacheControl = "no-cache"; // Tras actualizar, el navegador no se queda con el panel anterior.
                return siguiente(http);
            }
        );
}

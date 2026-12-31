using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>
/// Cambia el tráfico sin recargar Caddy: cada ruta lee su destino de un fichero compartido en cada petición. Una recarga corta
/// las conexiones nuevas que llegan en ese instante, así que solo se usa para crear una ruta o cambiar sus dominios. La API
/// va por un socket Unix y no por la red, porque las aplicaciones desplegadas comparten red con el proxy y podrían reconfigurarlo.
/// </summary>
public sealed class Caddy : IProxy, IDisposable
{
    private const string Servidor = "config/apps/http/servers/apps";
    private readonly HttpClient _http;
    private readonly string _destinos;
    private readonly Opciones _opciones;

    public Caddy(IOptions<Opciones> opciones)
    {
        _opciones = opciones.Value;
        // Junto al socket: es lo que comparten los dos contenedores, con la misma ruta en ambos.
        _destinos = Path.GetDirectoryName(_opciones.SocketCaddy)!.Replace('\\', '/') + "/destinos";
        _http = new HttpClient(
            new SocketsHttpHandler
            {
                ConnectCallback = async (_, ct) =>
                {
                    var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    try
                    {
                        await socket.ConnectAsync(new UnixDomainSocketEndPoint(_opciones.SocketCaddy), ct);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            }
        )
        {
            BaseAddress = new Uri("http://127.0.0.1/"),
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    /// <summary>Crea el servidor HTTP la primera vez y publica la entrada del webhook.</summary>
    public async Task PrepararAsync(CancellationToken ct)
    {
        if (await LeerAsync(Servidor, ct) is null)
            await EnviarAsync(
                HttpMethod.Put,
                Servidor,
                new JsonObject { ["listen"] = new JsonArray(_opciones.Https ? ":443" : ":80"), ["routes"] = new JsonArray() },
                ct
            );
        if (_opciones.Dominio is { Length: > 0 } dominio)
            await GuardarRutaAsync("zerodeployer", [dominio], Environment.MachineName + ":8080", "/webhooks/github", ct);
    }

    public async Task<Color?> ActivoAsync(Aplicacion app, CancellationToken ct)
    {
        var destino = Destino(await LeerAsync("id/" + Id(app.Nombre), ct));
        if (destino == EnFichero(Id(app.Nombre)))
            destino = File.Exists(Fichero(Id(app.Nombre))) ? await File.ReadAllTextAsync(Fichero(Id(app.Nombre)), ct) : null;
        foreach (var color in Enum.GetValues<Color>())
            if (destino?.StartsWith(Docker.Nombre(app, color) + ":", StringComparison.Ordinal) == true)
                return color;
        return null;
    }

    public Task CambiarAsync(Aplicacion app, Color color, CancellationToken ct) =>
        GuardarRutaAsync(app.Nombre, app.Dominios, $"{Docker.Nombre(app, color)}:{app.Puertos.Interno}", null, ct);

    // El prefijo separa las aplicaciones de la ruta propia: ningún nombre de aplicación contiene "_".
    private static string Id(string nombre) => "zd_" + nombre;

    private string Fichero(string id) => $"{_destinos}/{id}";

    private string EnFichero(string id) => $"{{file.{Fichero(id)}}}";

    private static string? Destino(JsonNode? ruta) => ruta?["handle"]?[0]?["upstreams"]?[0]?["dial"]?.GetValue<string>();

    private async Task GuardarRutaAsync(string nombre, IReadOnlyList<string> dominios, string destino, string? ruta, CancellationToken ct)
    {
        var condicion = new JsonObject { ["host"] = new JsonArray([.. dominios.Select(d => JsonValue.Create(d))]) };
        if (ruta is not null)
            condicion["path"] = new JsonArray(ruta);
        var id = Id(ruta is null ? nombre : "_" + nombre);
        var nueva = new JsonObject
        {
            ["@id"] = id,
            ["match"] = new JsonArray(condicion),
            ["terminal"] = true,
            ["handle"] = new JsonArray(
                new JsonObject { ["handler"] = "reverse_proxy", ["upstreams"] = new JsonArray(new JsonObject { ["dial"] = EnFichero(id) }) }
            ),
        };
        var actual = await LeerAsync("id/" + id, ct);
        // Si la ruta ya lee el fichero, escribirlo es el cambio de tráfico: va lo último. Si no, tiene que existir antes que ella.
        var yaLeeElFichero = Destino(actual) == EnFichero(id);
        if (!yaLeeElFichero)
            Escribir(id, destino);
        // Caddy guarda las rutas en disco y las recupera al reiniciar.
        if (actual is null)
            await EnviarAsync(HttpMethod.Post, Servidor + "/routes", nueva, ct);
        else if (!JsonNode.DeepEquals(actual, nueva))
            await EnviarAsync(HttpMethod.Patch, "id/" + id, nueva, ct);
        if (yaLeeElFichero)
            Escribir(id, destino);
    }

    private void Escribir(string id, string destino)
    {
        try
        {
            Directory.CreateDirectory(_destinos);
            File.WriteAllText(Fichero(id) + ".tmp", destino);
            File.Move(Fichero(id) + ".tmp", Fichero(id), overwrite: true); // Atómico: ninguna petición lo encuentra a medias.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new OperacionException("No se puede escribir el destino del tráfico: " + ex.Message, ex);
        }
    }

    private async Task<JsonNode?> LeerAsync(string ruta, CancellationToken ct)
    {
        using var respuesta = await PedirAsync(new HttpRequestMessage(HttpMethod.Get, ruta), ct);
        var texto = await respuesta.Content.ReadAsStringAsync(ct);
        if (respuesta.IsSuccessStatusCode)
            return JsonNode.Parse(texto);
        // Así dice Caddy que algo no existe, según sea un @id o una ruta de la configuración.
        if (respuesta.StatusCode == HttpStatusCode.NotFound || texto.Contains("invalid traversal path"))
            return null;
        throw new OperacionException($"El proxy ha respondido {(int)respuesta.StatusCode}: {texto}");
    }

    private async Task EnviarAsync(HttpMethod metodo, string ruta, JsonNode cuerpo, CancellationToken ct)
    {
        using var respuesta = await PedirAsync(new HttpRequestMessage(metodo, ruta) { Content = JsonContent.Create(cuerpo) }, ct);
        if (!respuesta.IsSuccessStatusCode)
            throw new OperacionException($"El proxy ha rechazado el cambio: {await respuesta.Content.ReadAsStringAsync(ct)}");
    }

    private async Task<HttpResponseMessage> PedirAsync(HttpRequestMessage peticion, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(peticion, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new OperacionException("El proxy no responde.", ex);
        }
    }

    public void Dispose() => _http.Dispose();
}

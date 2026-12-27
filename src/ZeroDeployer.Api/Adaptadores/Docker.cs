using System.Globalization;
using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>Usa el cliente de línea de comandos de Docker. Las etiquetas identifican lo que ha creado este servicio.</summary>
public class Docker(IOptions<Opciones> opciones) : IContenedores
{
    private const string EtiquetaApp = "zerodeployer.app";
    private const string EtiquetaSha = "zerodeployer.sha";
    private const int MaximoLogs = 200_000;

    public static string Nombre(Aplicacion app, Color color) => $"zd-{app.Nombre}-{color.ToString().ToLowerInvariant()}";
    private static string Imagen(Aplicacion app, CommitSha sha) => $"{app.Nombre}:{sha}";

    public async Task<bool> ExisteImagenAsync(Aplicacion app, CommitSha sha, CancellationToken ct) =>
        // Con la etiqueta, para no confundirla con una imagen ajena del mismo nombre.
        await DockerAsync("No se pueden consultar las imágenes", ct, "image", "ls", "-q", "--filter", $"label={EtiquetaApp}={app.Nombre}", "--filter", $"reference={Imagen(app, sha)}") != "";

    public Task ConstruirAsync(Aplicacion app, CommitSha sha, string directorio, Action<string> log, CancellationToken ct) =>
        Proceso.ExigirAsync("El build ha fallado", "docker", ["build", "--progress", "plain", "--label", $"{EtiquetaApp}={app.Nombre}",
            "-t", Imagen(app, sha), "-f", Path.Combine(directorio, app.Dockerfile), directorio], ct, log: log);

    public async Task ArrancarAsync(Aplicacion app, Color color, CommitSha sha, CancellationToken ct)
    {
        const string que = "No se puede arrancar el contenedor";
        var nombre = Nombre(app, color);
        await RetirarAsync(app, color, ct);
        List<string> argumentos = ["create", "--name", nombre, "--network", opciones.Value.Red, "--label", $"{EtiquetaApp}={app.Nombre}", "--label", $"{EtiquetaSha}={sha}",
            "--log-opt", "max-size=10m", "--log-opt", "max-file=3",
            // Con el mismo valor en las dos no puede usar swap: ralentizaría todo el servidor.
            "--memory", $"{app.MemoriaMb}m", "--memory-swap", $"{app.MemoriaMb}m", "--cpus", app.Cpus.ToString(CultureInfo.InvariantCulture)];
        if (app.Puerto(color) is { } puerto) argumentos.AddRange(["-p", $"127.0.0.1:{puerto}:{app.PuertoInterno}"]);
        foreach (var variable in app.Variables.Keys) argumentos.AddRange(["-e", variable]); // Sin valor: Docker lo toma del entorno.
        argumentos.Add(Imagen(app, sha));
        await Proceso.ExigirAsync(que, "docker", argumentos, ct, app.Variables);
        foreach (var red in app.Redes) await DockerAsync(que, ct, "network", "connect", red, nombre);
        await DockerAsync(que, ct, "start", nombre);
    }

    public Task ConsolidarAsync(Aplicacion app, Color color, CancellationToken ct) =>
        DockerAsync("No se puede configurar el contenedor", ct, "update", "--restart", "unless-stopped", Nombre(app, color));

    public async Task<Contenedor?> BuscarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        var texto = await DockerAsync("No se pueden consultar los contenedores", ct, "ps", "-a", "--filter", $"name=^{Nombre(app, color)}$", "--filter", $"label={EtiquetaApp}={app.Nombre}",
            "--format", $"{{{{.State}}}} {{{{.Label \"{EtiquetaSha}\"}}}}");
        return texto.Split(' ') is [var estado, var sha] ? new(CommitSha.Crear(sha), estado == "running") : null;
    }

    public async Task<string> LogsAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        var salida = await Proceso.EjecutarAsync("docker", ["logs", "--tail", "500", Nombre(app, color)], ct);
        var texto = $"{salida.Texto}\n{salida.Errores}".Trim();
        return texto.Length > MaximoLogs ? "[…]" + texto[^MaximoLogs..] : texto;
    }

    public async Task RetirarAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        if (await BuscarAsync(app, color, ct) is not { } contenedor) return;
        const string que = "No se puede retirar el contenedor";
        // stop envía SIGTERM y, si no termina a tiempo, SIGKILL.
        if (contenedor.EnMarcha) await DockerAsync(que, ct, "stop", "-t", app.ParadaSegundos.ToString(), Nombre(app, color));
        await DockerAsync(que, ct, "rm", "-f", Nombre(app, color));
    }

    public async Task LimpiarImagenesAsync(Aplicacion app, CommitSha enUso, CancellationToken ct)
    {
        var etiquetas = await DockerAsync("No se pueden consultar las imágenes", ct, "image", "ls", "--filter", $"label={EtiquetaApp}={app.Nombre}", "--format", "{{.Tag}}", app.Nombre);
        // Docker las lista de la más nueva a la más antigua.
        foreach (var sha in etiquetas.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => t != enUso.Valor && t != "<none>").Skip(Math.Max(0, opciones.Value.ImagenesConservadas - 1)))
            await DockerAsync("No se puede borrar una imagen antigua", ct, "image", "rm", Imagen(app, CommitSha.Crear(sha)));
    }

    public async Task LimpiarCacheAsync(CancellationToken ct)
    {
        if (opciones.Value.CacheBuildGb is > 0 and var gb) await DockerAsync("No se puede limpiar la caché de build", ct, "builder", "prune", "-f", "--max-used-space", $"{gb}gb");
    }

    private static Task<string> DockerAsync(string que, CancellationToken ct, params string[] argumentos) => Proceso.ExigirAsync(que, "docker", argumentos, ct);
}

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
        await DockerAsync(
            "No se pueden consultar las imágenes",
            ct,
            "image",
            "ls",
            "-q",
            "--filter",
            $"label={EtiquetaApp}={app.Nombre}",
            "--filter",
            $"reference={Imagen(app, sha)}"
        ) != "";

    public Task ConstruirAsync(Aplicacion app, CommitSha sha, string directorio, Action<string> log, CancellationToken ct) =>
        Proceso.ExigirAsync(
            "El build ha fallado",
            "docker",
            [
                "build",
                "--progress",
                "plain",
                "--label",
                $"{EtiquetaApp}={app.Nombre}",
                "-t",
                Imagen(app, sha),
                "-f",
                Path.Combine(directorio, app.Codigo.Dockerfile),
                directorio,
            ],
            ct,
            log: log
        );

    public async Task MigrarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct)
    {
        const string que = "La migración ha fallado";
        var nombre = $"zd-{app.Nombre}-migracion";
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromMinutes(app.Migracion.TimeoutMinutos));
        try
        {
            if (await BuscarAsync(app, nombre, ct) is { } anterior)
            {
                if (anterior.EnMarcha)
                {
                    log("Hay una migración en marcha de un despliegue interrumpido: se espera a que acabe.");
                    await DockerAsync(que, limite.Token, "wait", nombre);
                }
                await DockerAsync(que, ct, "rm", "-f", nombre);
            }
            await CrearAsync(que, app, nombre, sha, [], app.Migracion.Comando, ct);
            await Proceso.ExigirAsync(que, "docker", ["start", "--attach", nombre], limite.Token, log: log);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await DockerAsync(que, ct, "stop", "-t", app.Plazos.ParadaSegundos.ToString(), nombre);
            await DockerAsync(que, ct, "rm", "-f", nombre);
            throw new OperacionException($"La migración ha superado los {app.Migracion.TimeoutMinutos} minutos y se ha detenido.");
        }
        catch (OperacionException) when (!ct.IsCancellationRequested)
        {
            await Proceso.EjecutarAsync("docker", ["rm", "-f", nombre], ct); // Lo que importa es el error original.
            throw;
        }
        await DockerAsync("No se puede borrar el contenedor de la migración", ct, "rm", "-f", nombre);
    }

    public async Task ArrancarAsync(Aplicacion app, Color color, CommitSha sha, CancellationToken ct)
    {
        const string que = "No se puede arrancar el contenedor";
        await RetirarAsync(app, color, ct);
        await CrearAsync(
            que,
            app,
            Nombre(app, color),
            sha,
            app.Puertos.De(color) is { } puerto ? ["-p", $"127.0.0.1:{puerto}:{app.Puertos.Interno}"] : [],
            [],
            ct
        );
        await DockerAsync(que, ct, "start", Nombre(app, color));
    }

    private async Task CrearAsync(
        string que,
        Aplicacion app,
        string nombre,
        CommitSha sha,
        IEnumerable<string> extra,
        IEnumerable<string> comando,
        CancellationToken ct
    )
    {
        List<string> argumentos =
        [
            "create",
            "--name",
            nombre,
            "--network",
            opciones.Value.Red,
            "--label",
            $"{EtiquetaApp}={app.Nombre}",
            "--label",
            $"{EtiquetaSha}={sha}",
            "--log-opt",
            "max-size=10m",
            "--log-opt",
            "max-file=3",
            // Con el mismo valor en las dos no puede usar swap: ralentizaría todo el servidor.
            "--memory",
            $"{app.Limites.MemoriaMb}m",
            "--memory-swap",
            $"{app.Limites.MemoriaMb}m",
            "--cpus",
            app.Limites.Cpus.ToString(CultureInfo.InvariantCulture),
            // Quien se cuele en la aplicación no puede ganar permisos ni agotar los procesos del servidor.
            "--security-opt",
            "no-new-privileges",
            "--pids-limit",
            "512",
            "--cap-drop",
            "ALL",
            .. app.Limites.Capacidades.SelectMany(c => new[] { "--cap-add", c }),
            .. extra,
        ];
        foreach (var variable in app.Entorno.Variables.Keys)
            argumentos.AddRange(["-e", variable]); // Sin valor: Docker lo toma del entorno.
        argumentos.Add(Imagen(app, sha));
        argumentos.AddRange(comando);
        await Proceso.ExigirAsync(que, "docker", argumentos, ct, app.Entorno.Variables);
        foreach (var red in app.Redes)
            await DockerAsync(que, ct, "network", "connect", red, nombre);
    }

    public Task ConsolidarAsync(Aplicacion app, Color color, CancellationToken ct) =>
        DockerAsync("No se puede configurar el contenedor", ct, "update", "--restart", "unless-stopped", Nombre(app, color));

    public Task<Contenedor?> BuscarAsync(Aplicacion app, Color color, CancellationToken ct) => BuscarAsync(app, Nombre(app, color), ct);

    private static async Task<Contenedor?> BuscarAsync(Aplicacion app, string nombre, CancellationToken ct)
    {
        var texto = await DockerAsync(
            "No se pueden consultar los contenedores",
            ct,
            "ps",
            "-a",
            "--filter",
            $"name=^{nombre}$",
            "--filter",
            $"label={EtiquetaApp}={app.Nombre}",
            "--format",
            $"{{{{.State}}}} {{{{.Label \"{EtiquetaSha}\"}}}}"
        );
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
        if (await BuscarAsync(app, color, ct) is not { } contenedor)
            return;
        const string que = "No se puede retirar el contenedor";
        // stop envía SIGTERM y, si no termina a tiempo, SIGKILL.
        if (contenedor.EnMarcha)
            await DockerAsync(que, ct, "stop", "-t", app.Plazos.ParadaSegundos.ToString(), Nombre(app, color));
        await DockerAsync(que, ct, "rm", "-f", Nombre(app, color));
    }

    public async Task LimpiarImagenesAsync(Aplicacion app, CommitSha enUso, CancellationToken ct)
    {
        var etiquetas = await DockerAsync(
            "No se pueden consultar las imágenes",
            ct,
            "image",
            "ls",
            "--filter",
            $"label={EtiquetaApp}={app.Nombre}",
            "--format",
            "{{.Tag}}",
            app.Nombre
        );
        // Docker las lista de la más nueva a la más antigua.
        foreach (
            var sha in etiquetas
                .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t != enUso.Valor && t != "<none>")
                .Skip(Math.Max(0, opciones.Value.ImagenesConservadas - 1))
        )
            await DockerAsync("No se puede borrar una imagen antigua", ct, "image", "rm", Imagen(app, CommitSha.Crear(sha)));
    }

    public async Task LimpiarCacheAsync(CancellationToken ct)
    {
        if (opciones.Value.CacheBuildGb is > 0 and var gb)
            await DockerAsync("No se puede limpiar la caché de build", ct, "builder", "prune", "-f", "--max-used-space", $"{gb}gb");
    }

    private static Task<string> DockerAsync(string que, CancellationToken ct, params string[] argumentos) =>
        Proceso.ExigirAsync(que, "docker", argumentos, ct);
}

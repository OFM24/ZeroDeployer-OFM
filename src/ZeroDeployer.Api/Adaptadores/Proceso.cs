using System.Diagnostics;
using System.Text;
using ZeroDeployer.Application;

namespace ZeroDeployer.Api.Adaptadores;

internal sealed record Salida(int Codigo, string Texto, string Errores);

/// <summary>Ejecuta programas sin pasar por un shell: los argumentos nunca se interpretan.</summary>
internal static class Proceso
{
    /// <param name="variables">Van en el entorno y no en los argumentos, que cualquiera puede ver en la lista de procesos.</param>
    public static async Task<Salida> EjecutarAsync(
        string programa,
        IEnumerable<string> argumentos,
        CancellationToken ct,
        IEnumerable<KeyValuePair<string, string>>? variables = null,
        Action<string>? log = null
    )
    {
        var inicio = new ProcessStartInfo(programa, argumentos)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var (nombre, valor) in variables ?? [])
            inicio.Environment[nombre] = valor;
        using var proceso = Process.Start(inicio) ?? throw new OperacionException($"No se puede ejecutar {programa}.");
        proceso.StandardInput.Close(); // Nadie va a contestar: si pide una contraseña, que falle.
        var (texto, errores) = (new StringBuilder(), new StringBuilder());
        try
        {
            await Task.WhenAll(LeerAsync(proceso.StandardOutput, texto), LeerAsync(proceso.StandardError, errores));
            await proceso.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try
            {
                proceso.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
            throw;
        }
        return new(proceso.ExitCode, texto.ToString().Trim(), errores.ToString().Trim());

        async Task LeerAsync(StreamReader lector, StringBuilder destino)
        {
            while (await lector.ReadLineAsync(ct) is { } linea)
            {
                destino.AppendLine(linea);
                if (log is null)
                    continue;
                log(linea);
                // Ya está anotada: aquí solo hace falta el final, para explicar un fallo.
                if (destino.Length > 100_000)
                    destino.Remove(0, destino.Length - 10_000);
            }
        }
    }

    public static async Task<string> ExigirAsync(
        string que,
        string programa,
        IEnumerable<string> argumentos,
        CancellationToken ct,
        IEnumerable<KeyValuePair<string, string>>? variables = null,
        Action<string>? log = null
    )
    {
        var salida = await EjecutarAsync(programa, argumentos, ct, variables, log);
        if (salida.Codigo == 0)
            return salida.Texto;
        var final = string.Join(
            " ",
            salida.Errores.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(3)
        );
        throw new OperacionException($"{que}: {(final.Length > 500 ? final[^500..] : final)}");
    }
}

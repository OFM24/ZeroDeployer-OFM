using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

/// <summary>Un JSON y un log por despliegue. Mantiene abierto un fichero de bloqueo: dos procesos sobre los mismos datos desplegarían a la vez.</summary>
public sealed partial class RegistroFicheros : IRegistro, IDisposable
{
    private readonly string _carpeta;
    private readonly FileStream _bloqueo;
    private readonly Lock _escritura = new();

    public RegistroFicheros(IOptions<Opciones> opciones)
    {
        _carpeta = Path.Combine(opciones.Value.Datos, "despliegues");
        Directory.CreateDirectory(_carpeta);
        try { _bloqueo = new FileStream(Path.Combine(opciones.Value.Datos, "bloqueo"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new InvalidOperationException($"Ya hay otro ZeroDeployer usando {opciones.Value.Datos}.", ex); }
    }

    public void Guardar(Despliegue d)
    {
        var destino = Ruta(d.Id, "json");
        lock (_escritura)
        {
            File.WriteAllText(destino + ".tmp", JsonSerializer.Serialize(new Guardado(d.Id, d.Aplicacion, d.Sha.Valor, d.Origen, d.Estado, d.Color, d.Motivo, d.Creado, d.Terminado)));
            File.Move(destino + ".tmp", destino, overwrite: true); // Nunca queda un fichero a medias.
        }
    }

    public Despliegue? Obtener(string id) => FormatoId().IsMatch(id) && File.Exists(Ruta(id, "json")) ? Leer(Ruta(id, "json")) : null;
    public IReadOnlyList<Despliegue> Listar(string? aplicacion, int maximo) => Todos().Where(d => aplicacion is null || d.Aplicacion == aplicacion).Take(maximo).ToList();
    public IReadOnlyList<Despliegue> SinTerminar() => Todos().Where(d => !d.HaTerminado).ToList();

    public void Anotar(string id, string linea)
    {
        lock (_escritura) File.AppendAllText(Ruta(id, "log"), $"{DateTime.UtcNow:HH:mm:ss} {linea}\n");
    }

    public string LeerLog(string id)
    {
        lock (_escritura) return FormatoId().IsMatch(id) && File.Exists(Ruta(id, "log")) ? File.ReadAllText(Ruta(id, "log")) : "";
    }

    public void Dispose() => _bloqueo.Dispose();

    private IEnumerable<Despliegue> Todos() => Directory.GetFiles(_carpeta, "*.json").OrderDescending(StringComparer.Ordinal).Select(Leer);
    private string Ruta(string id, string extension) => Path.Combine(_carpeta, $"{id}.{extension}");

    private static Despliegue Leer(string ruta)
    {
        var g = JsonSerializer.Deserialize<Guardado>(File.ReadAllText(ruta))!;
        return Despliegue.Restaurar(g.Id, g.Aplicacion, CommitSha.Crear(g.Sha), g.Origen, g.Estado, g.Color, g.Motivo, g.Creado, g.Terminado);
    }

    private sealed record Guardado(string Id, string Aplicacion, string Sha, Origen Origen, Estado Estado, Color? Color, string? Motivo, DateTime Creado, DateTime? Terminado);

    // El id llega en la URL: sin esto serviría para leer otros ficheros.
    [GeneratedRegex(@"\A[0-9]{17}-[0-9a-f]{6}\z")] private static partial Regex FormatoId();
}

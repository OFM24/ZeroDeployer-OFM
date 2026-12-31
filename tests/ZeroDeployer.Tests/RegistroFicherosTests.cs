using Microsoft.Extensions.Options;
using ZeroDeployer.Api;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public sealed class RegistroFicherosTests : IDisposable
{
    private readonly string _carpeta = Directory.CreateTempSubdirectory("zd-tests-").FullName;
    private readonly RegistroFicheros _registro;
    private DateTime _ahora = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public RegistroFicherosTests() =>
        _registro = new(Options.Create(new Opciones { Datos = _carpeta, DesplieguesConservados = 2 }), maximoLog: 1000);

    public void Dispose()
    {
        _registro.Dispose();
        Directory.Delete(_carpeta, recursive: true);
    }

    private Despliegue Guardar(string aplicacion, bool terminado = true)
    {
        var d = new Despliegue(aplicacion, CommitSha.Crear(new('a', 40)), Origen.Manual, _ahora = _ahora.AddSeconds(1));
        _registro.Guardar(d);
        _registro.Anotar(d.Id, "hola");
        if (!terminado)
            return d;
        d.Terminar(Estado.Fallido, "motivo", _ahora);
        _registro.Guardar(d);
        return d;
    }

    [Fact]
    public void Conserva_los_ultimos_de_cada_aplicacion_y_los_que_no_han_terminado()
    {
        var pendiente = Guardar("a", terminado: false);
        var otra = Guardar("b");
        var a = Enumerable.Range(0, 4).Select(_ => Guardar("a")).ToList();

        Assert.Equal([a[3].Id, a[2].Id, pendiente.Id], _registro.Listar("a", 50).Select(d => d.Id));
        Assert.Equal(otra.Id, Assert.Single(_registro.Listar("b", 50)).Id);
        Assert.Equal((null, ""), (_registro.Obtener(a[0].Id), _registro.LeerLog(a[0].Id)));
        Assert.Equal(4 * 2, Directory.GetFiles(Path.Combine(_carpeta, "despliegues")).Length); // Sin logs huérfanos.
    }

    [Theory]
    [InlineData(6, "null", "null", Estado.Drenando)] // En producción, pero sin color.
    [InlineData(7, "null", "null", Estado.Completado)] // Terminado sin fecha.
    [InlineData(9, "2", "\"2026-01-01T00:01:00Z\"", Estado.Cancelado)] // Cancelado después de arrancar: así acaba uno interrumpido.
    public void Lee_lo_guardado_aunque_su_historia_no_encaje(int estado, string color, string terminado, Estado esperado)
    {
        const string id = "20260101000000000-abcdef";
        File.WriteAllText(
            Path.Combine(_carpeta, "despliegues", id + ".json"),
            $$"""{"Id":"{{id}}","Aplicacion":"a","Sha":"{{new string('a', 40)}}","Origen":1,"Estado":{{estado}},"Color":{{color}},"Motivo":null,"Creado":"2026-01-01T00:00:00Z","Terminado":{{terminado}}}"""
        );
        Assert.Equal(esperado, _registro.Obtener(id)!.Estado);
        Assert.Equal(id, Assert.Single(_registro.Listar("a", 50)).Id);
    }

    [Fact]
    public void Recorta_la_salida_de_los_programas_pero_no_lo_que_anota_el_servicio()
    {
        var id = Guardar("a", terminado: false).Id;
        for (var i = 0; i < 500; i++)
            _registro.AnotarSalida(id, "línea de build");
        _registro.AnotarSalida(id, new string('x', 50_000));
        _registro.Anotar(id, "== Fallido");

        var log = _registro.LeerLog(id);
        Assert.InRange(log.Length, 900, 1300);
        Assert.Single(log.Split('\n'), l => l.Contains("se ha descartado"));
        Assert.EndsWith("== Fallido\n", log);
    }
}

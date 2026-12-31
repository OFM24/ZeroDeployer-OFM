using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class ConsultarAplicacionesTests
{
    private static readonly CommitSha Sha = CommitSha.Crear(new string('a', 40));
    private readonly ServidorFalso _servidor = new();

    private async Task<EstadoAplicacion> ConsultarAsync(IProxy? proxy = null) =>
        Assert.Single(
            await new ConsultarAplicaciones([Ejemplos.Tienda.Crear()], proxy ?? _servidor, _servidor, _servidor, _servidor).EjecutarAsync(
                default
            )
        );

    [Fact]
    public async Task Dice_que_color_recibe_el_trafico_y_que_version_tiene()
    {
        (_servidor.Activo, _servidor.Contenedores[Color.Green]) = (Color.Green, new(Sha, true));
        var estado = await ConsultarAsync();
        Assert.Equal((Color.Green, null, null), (estado.Activo, estado.Fallo, estado.Error));
        Assert.Equal([new(Color.Blue, null), new(Color.Green, new(Sha, true))], estado.Colores);
    }

    [Fact]
    public async Task Prueba_la_salud_solo_de_la_version_activa()
    {
        _servidor.Salud = color => $"{color}: 503";
        Assert.Null((await ConsultarAsync()).Fallo); // Sin desplegar no hay nada que probar.
        _servidor.Activo = Color.Blue;
        Assert.Equal("Blue: 503", (await ConsultarAsync()).Fallo);
        Assert.Single(_servidor.Pasos, "salud");
    }

    [Fact]
    public async Task Si_el_proxy_no_responde_lo_cuenta_en_vez_de_fallar() =>
        Assert.Equal("El proxy no responde.", (await ConsultarAsync(new ProxyCaido())).Error);

    private sealed class ProxyCaido : IProxy
    {
        public Task PrepararAsync(CancellationToken ct) => throw new NotSupportedException();

        public Task<Color?> ActivoAsync(Aplicacion app, CancellationToken ct) => throw new OperacionException("El proxy no responde.");

        public Task CambiarAsync(Aplicacion app, Color color, CancellationToken ct) => throw new NotSupportedException();
    }
}

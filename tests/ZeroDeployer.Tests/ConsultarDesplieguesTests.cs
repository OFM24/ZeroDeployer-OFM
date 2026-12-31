using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class ConsultarDesplieguesTests
{
    [Fact]
    public void Da_solo_la_parte_del_log_que_falta_por_leer()
    {
        var servidor = new ServidorFalso { Log = "0123456789" };
        var d = new Despliegue("tienda", CommitSha.Crear(new('a', 40)), Origen.Manual, DateTime.UtcNow);
        servidor.Guardar(d);
        var caso = new ConsultarDespliegues(servidor);

        Assert.Equal(["0123456789", "0123456789", "789", "", ""], new[] { 0, -5, 7, 10, 99 }.Select(desde => caso.LeerLog(d.Id, desde)));
        Assert.Null(caso.LeerLog("otro"));
        Assert.Null(caso.Obtener("otro"));
    }
}

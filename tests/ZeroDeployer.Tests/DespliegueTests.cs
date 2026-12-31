using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class DespliegueTests
{
    private static readonly DateTime Ahora = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly CommitSha Sha = CommitSha.Crear(new('a', 40));

    // Escrita aparte de la del dominio, para que cambiar una sola no pase inadvertido.
    private static readonly Dictionary<Estado, Estado[]> Permitidos = new()
    {
        [Estado.EnCola] = [Estado.EsperandoTests, Estado.Construyendo, Estado.Cancelado, Estado.Fallido],
        [Estado.EsperandoTests] = [Estado.Construyendo, Estado.Cancelado, Estado.Fallido],
        [Estado.Construyendo] = [Estado.Migrando, Estado.Arrancando, Estado.Fallido],
        [Estado.Migrando] = [Estado.Arrancando, Estado.Fallido],
        [Estado.Arrancando] = [Estado.Verificando, Estado.Fallido],
        [Estado.Verificando] = [Estado.CambiandoTrafico, Estado.Fallido],
        [Estado.CambiandoTrafico] = [Estado.Drenando, Estado.Fallido],
        [Estado.Drenando] = [Estado.Revirtiendo, Estado.Completado, Estado.Fallido],
        [Estado.Revirtiendo] = [Estado.Revertido, Estado.Completado],
        [Estado.Completado] = [],
        [Estado.Fallido] = [],
        [Estado.Cancelado] = [],
        [Estado.Revertido] = [],
    };

    public static TheoryData<Estado> Todos => [.. Enum.GetValues<Estado>()];

    private static Despliegue En(Estado estado, Color? color = Color.Green) =>
        Despliegue.Restaurar("1", "tienda", Sha, Origen.Webhook, estado, color, null, Ahora, null);

    [Theory]
    [MemberData(nameof(Todos))]
    public void Solo_admite_los_pasos_de_la_tabla(Estado desde)
    {
        foreach (var hasta in Enum.GetValues<Estado>())
        {
            var admitidos = new[] { Admite(d => d.Avanzar(hasta)), Admite(d => d.Terminar(hasta, null, Ahora)) };
            // Los finales se alcanzan terminando, no avanzando: si no, quedarían sin fecha.
            var esperados = Permitidos[desde].Contains(hasta)
                ? new[] { Permitidos[hasta].Length > 0, Permitidos[hasta].Length == 0 }
                : [false, false];
            Assert.True(esperados.SequenceEqual(admitidos), $"{desde} → {hasta}");
        }

        bool Admite(Action<Despliegue> accion)
        {
            var d = En(desde);
            try
            {
                accion(d);
                return true;
            }
            catch (DominioException)
            {
                Assert.Equal((desde, (DateTime?)null), (d.Estado, d.Terminado));
                return false;
            }
        }
    }

    [Theory]
    [InlineData(Estado.Construyendo, Estado.Arrancando)]
    [InlineData(Estado.Arrancando, Estado.Verificando)]
    [InlineData(Estado.CambiandoTrafico, Estado.Drenando)]
    [InlineData(Estado.Drenando, Estado.Revirtiendo)]
    public void Desde_que_arranca_tiene_color(Estado desde, Estado hasta)
    {
        Assert.Throws<DominioException>(() => En(desde, color: null).Avanzar(hasta));
        var d = En(desde, color: null);
        d.Avanzar(hasta, Color.Blue);
        Assert.Equal((hasta, Color.Blue), (d.Estado, d.Color));
    }

    [Theory]
    [MemberData(nameof(Todos))]
    public void Tras_una_caida_se_cierra_desde_cualquier_punto(Estado estado)
    {
        foreach (var enProduccion in new[] { true, false })
        {
            var d = En(estado, color: null); // Sin color: lo guardado puede venir de una versión que no lo exigía.
            if (d.HaTerminado)
            {
                Assert.Throws<DominioException>(() => d.CerrarInterrumpido(enProduccion, "x", Ahora));
                continue;
            }
            d.CerrarInterrumpido(enProduccion, "se reinició", Ahora);
            var esperado = (estado, enProduccion) switch
            {
                (Estado.CambiandoTrafico or Estado.Drenando or Estado.Revirtiendo, true) => Estado.Completado,
                (Estado.Revirtiendo, false) => Estado.Revertido,
                _ => Estado.Cancelado,
            };
            Assert.Equal((esperado, "se reinició", Ahora), (d.Estado, d.Motivo, d.Terminado));
        }
    }
}

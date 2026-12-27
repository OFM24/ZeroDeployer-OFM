namespace ZeroDeployer.Domain;

public enum Estado
{
    EnCola = 1,
    Construyendo = 2,
    Arrancando = 3,
    Verificando = 4,
    CambiandoTrafico = 5,
    /// <summary>La versión nueva ya recibe el tráfico; falta retirar la antigua.</summary>
    Drenando = 6,
    Completado = 7,
    Fallido = 8,
    /// <summary>No llegó a hacer falta: otro commit lo sustituyó.</summary>
    Cancelado = 9,
    /// <summary>Falló con tráfico real: la anterior vuelve a atender.</summary>
    Revertido = 10,
    /// <summary>Decidido, pero sin acabar. Se guarda antes de tocar la ruta, para no volver a desplegar el commit malo tras un reinicio.</summary>
    Revirtiendo = 11,
    /// <summary>Antes de construir. Su número no sigue el orden porque los guardados ya usan los demás.</summary>
    EsperandoTests = 12,
    /// <summary>Entre construir y arrancar.</summary>
    Migrando = 13
}

public enum Origen
{
    Webhook = 1,
    /// <summary>Pedido por la API: puede ser cualquier commit, también uno anterior.</summary>
    Manual = 2
}

/// <summary>Intento de poner un commit en producción. Solo avanza; al terminar no cambia más.</summary>
public class Despliegue
{
    public Despliegue(string aplicacion, CommitSha sha, Origen origen, DateTime ahoraUtc)
    {
        (Id, Aplicacion, Sha, Origen, Creado) = ($"{ahoraUtc:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..6]}", aplicacion, sha, origen, ahoraUtc);
    }

    private static readonly Estado[] Orden =
        [Estado.EnCola, Estado.EsperandoTests, Estado.Construyendo, Estado.Migrando, Estado.Arrancando, Estado.Verificando, Estado.CambiandoTrafico, Estado.Drenando];

    private Despliegue() { }

    /// <summary>Empieza por la fecha: ordenarlos por Id es ordenarlos por antigüedad.</summary>
    public string Id { get; private set; } = null!;
    public string Aplicacion { get; private set; } = null!;
    public CommitSha Sha { get; private set; } = null!;
    public Origen Origen { get; private set; }
    public Estado Estado { get; private set; } = Estado.EnCola;
    public Color? Color { get; private set; }
    public string? Motivo { get; private set; }
    public DateTime Creado { get; private set; }
    public DateTime? Terminado { get; private set; }

    public bool HaTerminado => EsFinal(Estado);

    /// <summary>Recupera uno guardado.</summary>
    public static Despliegue Restaurar(string id, string aplicacion, CommitSha sha, Origen origen, Estado estado, Color? color, string? motivo, DateTime creado, DateTime? terminado) => new()
    {
        Id = id, Aplicacion = aplicacion, Sha = sha, Origen = origen, Estado = estado, Color = color, Motivo = motivo, Creado = creado, Terminado = terminado
    };

    public void Avanzar(Estado siguiente, Color? color = null)
    {
        var (desde, hasta) = (Array.IndexOf(Orden, Estado), Array.IndexOf(Orden, siguiente));
        var permitido = siguiente == Estado.Revirtiendo ? Estado == Estado.Drenando : desde >= 0 && hasta > desde;
        if (!permitido) throw new DominioException($"Un despliegue {Estado} no puede pasar a {siguiente}.");
        (Estado, Color) = (siguiente, color ?? Color);
    }

    public void Terminar(Estado final, string? motivo, DateTime ahoraUtc)
    {
        if (HaTerminado || !EsFinal(final) || (final == Estado.Revertido && Estado != Estado.Revirtiendo)) throw new DominioException($"Un despliegue {Estado} no puede terminar como {final}.");
        (Estado, Motivo, Terminado) = (final, motivo, ahoraUtc);
    }

    private static bool EsFinal(Estado estado) => estado is Estado.Completado or Estado.Fallido or Estado.Cancelado or Estado.Revertido;
}

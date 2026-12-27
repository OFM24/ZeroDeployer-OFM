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
    Cancelado = 9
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

    public bool HaTerminado => Estado is Estado.Completado or Estado.Fallido or Estado.Cancelado;

    /// <summary>Recupera uno guardado.</summary>
    public static Despliegue Restaurar(string id, string aplicacion, CommitSha sha, Origen origen, Estado estado, Color? color, string? motivo, DateTime creado, DateTime? terminado) => new()
    {
        Id = id, Aplicacion = aplicacion, Sha = sha, Origen = origen, Estado = estado, Color = color, Motivo = motivo, Creado = creado, Terminado = terminado
    };

    public void Avanzar(Estado siguiente, Color? color = null)
    {
        if (HaTerminado || siguiente <= Estado || siguiente >= Estado.Completado) throw new DominioException($"Un despliegue {Estado} no puede pasar a {siguiente}.");
        (Estado, Color) = (siguiente, color ?? Color);
    }

    public void Terminar(Estado final, string? motivo, DateTime ahoraUtc)
    {
        if (HaTerminado || final < Estado.Completado) throw new DominioException($"Un despliegue {Estado} no puede terminar como {final}.");
        (Estado, Motivo, Terminado) = (final, motivo, ahoraUtc);
    }
}

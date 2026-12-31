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

    /// <summary>
    /// Decidido, pero sin acabar. Se guarda antes de tocar la ruta, para no volver a desplegar el commit malo tras un
    /// reinicio.
    /// </summary>
    Revirtiendo = 11,

    /// <summary>Antes de construir. Su número no sigue el orden porque los guardados ya usan los demás.</summary>
    EsperandoTests = 12,

    /// <summary>Entre construir y arrancar.</summary>
    Migrando = 13,
}

public enum Origen
{
    Webhook = 1,

    /// <summary>Pedido por la API: puede ser cualquier commit, también uno anterior.</summary>
    Manual = 2,
}

/// <summary>Intento de poner un commit en producción. Solo avanza; al terminar no cambia más.</summary>
public class Despliegue
{
    public Despliegue(string aplicacion, CommitSha sha, Origen origen, DateTime ahoraUtc)
    {
        Id = $"{ahoraUtc:yyyyMMddHHmmssfff}-{Guid.NewGuid().ToString("N")[..6]}";
        (Aplicacion, Sha, Origen, Creado) = (aplicacion, sha, origen, ahoraUtc);
    }

    /// <summary>A qué se puede pasar desde cada estado, finales incluidos. Los finales no están: de ellos no se sale.</summary>
    private static readonly Dictionary<Estado, Estado[]> Siguientes = new()
    {
        [Estado.EnCola] = [Estado.EsperandoTests, Estado.Construyendo, Estado.Cancelado, Estado.Fallido],
        [Estado.EsperandoTests] = [Estado.Construyendo, Estado.Cancelado, Estado.Fallido],
        [Estado.Construyendo] = [Estado.Migrando, Estado.Arrancando, Estado.Fallido],
        [Estado.Migrando] = [Estado.Arrancando, Estado.Fallido],
        [Estado.Arrancando] = [Estado.Verificando, Estado.Fallido],
        [Estado.Verificando] = [Estado.CambiandoTrafico, Estado.Fallido],
        [Estado.CambiandoTrafico] = [Estado.Drenando, Estado.Fallido],
        // Fallido solo si no se ha podido ni guardar que empezaba el drenaje.
        [Estado.Drenando] = [Estado.Revirtiendo, Estado.Completado, Estado.Fallido],
        // Completado si no se ha podido volver atrás: la nueva sigue en producción.
        [Estado.Revirtiendo] = [Estado.Revertido, Estado.Completado],
    };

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

    /// <summary>
    /// Recupera uno guardado tal como esté: el historial se tiene que poder leer aunque hoy ya no se pudiera llegar a ese
    /// estado.
    /// </summary>
    public static Despliegue Restaurar(
        string id,
        string aplicacion,
        CommitSha sha,
        Origen origen,
        Estado estado,
        Color? color,
        string? motivo,
        DateTime creado,
        DateTime? terminado
    ) =>
        new()
        {
            Id = id,
            Aplicacion = aplicacion,
            Sha = sha,
            Origen = origen,
            Estado = estado,
            Color = color,
            Motivo = motivo,
            Creado = creado,
            Terminado = terminado,
        };

    public void Avanzar(Estado siguiente, Color? color = null)
    {
        if (EsFinal(siguiente) || !PuedePasarA(siguiente))
            throw new DominioException($"Un despliegue {Estado} no puede pasar a {siguiente}.");
        if (TieneContenedor(siguiente) && (color ?? Color) is null)
            throw new DominioException($"Un despliegue no puede pasar a {siguiente} sin color.");
        (Estado, Color) = (siguiente, color ?? Color);
    }

    public void Terminar(Estado final, string? motivo, DateTime ahoraUtc)
    {
        if (!EsFinal(final) || !PuedePasarA(final))
            throw new DominioException($"Un despliegue {Estado} no puede terminar como {final}.");
        (Estado, Motivo, Terminado) = (final, motivo, ahoraUtc);
    }

    /// <summary>
    /// Cierra uno que se quedó a medias al caerse el servicio. Puede estar en cualquier punto, así que el final no sale de la tabla,
    /// sino de lo que se decidió antes de la caída y de quién atiende ahora.
    /// </summary>
    /// <param name="enProduccion">Su versión es la que recibe el tráfico.</param>
    public void CerrarInterrumpido(bool enProduccion, string motivo, DateTime ahoraUtc)
    {
        if (HaTerminado)
            throw new DominioException($"Un despliegue {Estado} no se puede cerrar como interrumpido.");
        var final = Estado switch
        {
            Estado.CambiandoTrafico or Estado.Drenando or Estado.Revirtiendo when enProduccion => Estado.Completado,
            Estado.Revirtiendo => Estado.Revertido,
            _ => Estado.Cancelado,
        };
        (Estado, Motivo, Terminado) = (final, motivo, ahoraUtc);
    }

    private bool PuedePasarA(Estado siguiente) => Siguientes.TryGetValue(Estado, out var admitidos) && admitidos.Contains(siguiente);

    private static bool EsFinal(Estado estado) => estado is Estado.Completado or Estado.Fallido or Estado.Cancelado or Estado.Revertido;

    private static bool TieneContenedor(Estado estado) =>
        estado is Estado.Arrancando or Estado.Verificando or Estado.CambiandoTrafico or Estado.Drenando or Estado.Revirtiendo;
}

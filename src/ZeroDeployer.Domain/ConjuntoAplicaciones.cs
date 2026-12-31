namespace ZeroDeployer.Domain;

/// <summary>Lo que se exige a las aplicaciones de un mismo servidor, además de que cada una sea válida.</summary>
public static class ConjuntoAplicaciones
{
    /// <exception cref="DominioException">Dos comparten algo que solo puede ser de una.</exception>
    public static void ExigirDistintas(IReadOnlyCollection<Aplicacion> aplicaciones)
    {
        ExigirSinRepetir("el nombre", aplicaciones.Select(a => a.Nombre));
        ExigirSinRepetir("el dominio", aplicaciones.SelectMany(a => a.Dominios).Select(d => d.ToLowerInvariant()));
        ExigirSinRepetir(
            "el puerto",
            aplicaciones.SelectMany(a => new[] { a.Puertos.Blue, a.Puertos.Green }).OfType<int>().Select(p => p.ToString())
        );
    }

    private static void ExigirSinRepetir(string que, IEnumerable<string> valores)
    {
        if (valores.GroupBy(v => v).FirstOrDefault(g => g.Count() > 1) is { } repetido)
            throw new DominioException($"Dos aplicaciones comparten {que} '{repetido.Key}'.");
    }
}

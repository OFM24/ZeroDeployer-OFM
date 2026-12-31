namespace ZeroDeployer.Domain;

// Las partes de una aplicación. Por separado son solo datos: las comprueba Aplicacion, que es quien las reúne.

/// <param name="Repositorio">Como lo nombra GitHub: propietario/repositorio.</param>
/// <param name="Url">De dónde se descarga. Null: de GitHub.</param>
/// <param name="Token">De solo lectura, para un repositorio privado.</param>
/// <param name="Dockerfile">Su ruta dentro del repositorio.</param>
public sealed record OrigenCodigo(string Repositorio, string? Url, string? Token, string Rama, string Dockerfile)
{
    public bool EnGitHub => Url is null;
    public string UrlGit => Url ?? $"https://github.com/{Repositorio}.git";

    /// <summary>Sin el token ni la dirección, que también puede llevar uno.</summary>
    public override string ToString() => $"{Repositorio} ({Rama})";
}

/// <param name="Interno">En el que escucha dentro del contenedor.</param>
/// <param name="Blue">Opcional, como <paramref name="Green"/>: publica ese color en 127.0.0.1 para poder mirarlo desde el
/// servidor. El tráfico no pasa por él.</param>
public sealed record Puertos(int Interno, int? Blue, int? Green)
{
    public int? De(Color color) => color == Color.Blue ? Blue : Green;
}

public sealed record Salud(string Ruta, int IntervaloSegundos, int TimeoutSegundos);

/// <param name="EsperarTests">Un push solo se despliega si pasan los tests de su commit. Lo pedido a mano no espera.</param>
/// <param name="PublicarEstado">Muestra en cada commit cómo ha ido su despliegue.</param>
public sealed record IntegracionGitHub(bool EsperarTests, int TestsTimeoutMinutos, int TestsIntervaloSegundos, bool PublicarEstado);

/// <param name="DrenajeSegundos">Espera entre el cambio de tráfico y el SIGTERM a la versión antigua. Mientras dura, se
/// puede volver a ella al instante.</param>
/// <param name="ParadaSegundos">Margen tras el SIGTERM antes de matar el proceso.</param>
public sealed record Plazos(int BuildMinutos, int DrenajeSegundos, int ParadaSegundos);

/// <param name="MemoriaMb">Si la supera, el sistema mata el proceso y Docker lo reinicia. Durante un despliegue hay dos
/// versiones, cada una con su límite.</param>
/// <param name="Capacidades">Permisos de Linux que conserva el contenedor. Solo hacen falta si arranca como root y cambia de
/// usuario.</param>
public sealed record Limites(int MemoriaMb, decimal Cpus, IReadOnlyList<string> Capacidades);

/// <param name="Comando">Se ejecuta con la imagen nueva antes de arrancarla. Vacío: no hay migraciones.</param>
public sealed record Migracion(IReadOnlyList<string> Comando, int TimeoutMinutos)
{
    public bool Hay => Comando.Count > 0;
}

/// <param name="AppConfigUrl">De dónde salen más variables, que se leen en cada despliegue. Si se repiten, ganan las de
/// <paramref name="Variables"/>.</param>
public sealed record Entorno(IReadOnlyDictionary<string, string> Variables, string? AppConfigUrl, string? AppConfigKey)
{
    /// <summary>Solo cuántas: aquí es donde van las contraseñas.</summary>
    public override string ToString() => $"{Variables.Count} variables";
}

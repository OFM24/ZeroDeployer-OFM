using Microsoft.Extensions.Options;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api;

/// <summary>Decide qué adaptador hay detrás de cada puerto. Es el único sitio, aparte de los propios adaptadores, que los conoce.</summary>
public static class Composicion
{
    public static void AgregarZeroDeployer(this IServiceCollection servicios, IReadOnlyList<Aplicacion> aplicaciones)
    {
        servicios.AddOptions<Opciones>().BindConfiguration("ZeroDeployer").ValidateDataAnnotations().ValidateOnStart();
        servicios.AddSingleton(aplicaciones);
        servicios.AddSingleton(TimeProvider.System);
        servicios.AgregarAdaptadoresDeSalida();
        servicios.AgregarCasosDeUso();
        servicios.AddSingleton(s => new WebhookGitHub(s.GetRequiredService<SolicitarDespliegue>(), Ajustes(s).SecretoWebhook));
        servicios.AddHostedService<Trabajador>();
    }

    private static void AgregarAdaptadoresDeSalida(this IServiceCollection servicios)
    {
        servicios.AddSingleton<IRegistro, RegistroFicheros>();
        servicios.AddSingleton<IGit, Git>();
        servicios.AddSingleton<IContenedores, Docker>();
        servicios.AddSingleton<IProxy, Caddy>();

        servicios.AddSingleton(s => new ApiGitHub(
            new HttpClient { BaseAddress = new(Ajustes(s).ApiGitHub), Timeout = TimeSpan.FromSeconds(10) },
            s.GetRequiredService<ILogger<ApiGitHub>>()
        ));
        servicios.AddSingleton<ITests>(s => s.GetRequiredService<ApiGitHub>());
        servicios.AddSingleton<IEstadoCommit>(s => s.GetRequiredService<ApiGitHub>());

        servicios.AddSingleton<IVariables>(new AppConfig(new HttpClient { Timeout = TimeSpan.FromSeconds(15) }));
        servicios.AddSingleton<ISondaSalud>(
            new SondaHttp(
                new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) }
            )
        );
        servicios.AddSingleton<IAvisos>(s => new Avisos(
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            s.GetRequiredService<IOptions<Opciones>>(),
            s.GetRequiredService<ILogger<Avisos>>()
        ));
    }

    private static void AgregarCasosDeUso(this IServiceCollection servicios)
    {
        servicios.AddSingleton<Cola>();
        servicios.AddSingleton(s => new TurnosBuild(Ajustes(s).BuildsSimultaneos));
        servicios.AddSingleton<Seguimiento>();
        servicios.AddSingleton<FaseDescarte>();
        servicios.AddSingleton<FaseImagen>();
        servicios.AddSingleton<FaseProduccion>();
        servicios.AddSingleton<Desplegar>();
        servicios.AddSingleton<Recuperar>();
        servicios.AddSingleton<Vigilar>();
        servicios.AddSingleton<SolicitarDespliegue>();
        servicios.AddSingleton<ConsultarAplicaciones>();
        servicios.AddSingleton<ConsultarDespliegues>();
    }

    private static Opciones Ajustes(IServiceProvider servicios) => servicios.GetRequiredService<IOptions<Opciones>>().Value;
}

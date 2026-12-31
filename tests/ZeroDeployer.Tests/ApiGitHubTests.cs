using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using ZeroDeployer.Api;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class ApiGitHubTests
{
    private static readonly CommitSha Sha = CommitSha.Crear(new('a', 40));
    private static readonly OpcionesAplicacion Opciones = Ejemplos.Tienda with
    {
        TokenGit = "secreto",
        Rama = "rama/x",
        PublicarEstado = true,
    };
    private static readonly Aplicacion App = Opciones.Crear();

    private sealed class Servidor(Func<HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? Peticion;
        public string? Cuerpo;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage peticion, CancellationToken ct)
        {
            (Peticion, Cuerpo) = (peticion, peticion.Content is null ? null : await peticion.Content.ReadAsStringAsync(ct));
            return responder();
        }
    }

    private static (ApiGitHub Api, Servidor Servidor) Crear(Func<HttpResponseMessage> responder)
    {
        var servidor = new Servidor(responder);
        return (new(new HttpClient(servidor) { BaseAddress = new("https://api.github.com/") }, NullLogger<ApiGitHub>.Instance), servidor);
    }

    [Theory]
    [InlineData("", EstadoTests.SinEmpezar, "")]
    [InlineData("completed success", EstadoTests.Superados, "")]
    [InlineData("completed success,completed skipped,completed neutral", EstadoTests.Superados, "")]
    [InlineData("completed success,in_progress ", EstadoTests.EnMarcha, "f1")]
    [InlineData("in_progress ,completed failure", EstadoTests.Fallidos, "f1 (failure)")]
    [InlineData("completed cancelled", EstadoTests.Fallidos, "f0 (cancelled)")]
    public async Task Resume_las_ejecuciones(string ejecuciones, EstadoTests estado, string detalle)
    {
        var lista = ejecuciones
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Split(' '))
            .Select(
                (e, i) =>
                    new
                    {
                        name = "f" + i,
                        status = e[0],
                        conclusion = e[1] == "" ? null : e[1],
                    }
            );
        var (api, servidor) = Crear(() =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { total_count = 1, workflow_runs = lista })) }
        );
        Assert.Equal(new ResultadoTests(estado, detalle), await api.ConsultarAsync(App, Sha, default));
        Assert.Equal(
            $"/repos/ofm/tienda/actions/runs?head_sha={Sha}&branch=rama%2Fx&event=push&per_page=100",
            servidor.Peticion!.RequestUri!.PathAndQuery
        );
        Assert.Equal("Bearer secreto", servidor.Peticion.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Distingue_la_falta_de_permiso_de_un_fallo_pasajero()
    {
        foreach (var codigo in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound })
            Assert.Contains(
                "Actions: read",
                (await Assert.ThrowsAsync<OperacionException>(() => Crear(() => new(codigo)).Api.ConsultarAsync(App, Sha, default))).Message
            );
        Func<HttpResponseMessage>[] pasajeros =
        [
            () => new(HttpStatusCode.BadGateway),
            () => throw new HttpRequestException(),
            () => throw new TaskCanceledException(),
            () => new(HttpStatusCode.OK) { Content = new StringContent("<html>") },
            () => new(HttpStatusCode.Forbidden) { Headers = { { "X-RateLimit-Remaining", "0" } } },
        ];
        foreach (var respuesta in pasajeros)
            Assert.Equal(EstadoTests.EnMarcha, (await Crear(respuesta).Api.ConsultarAsync(App, Sha, default)).Estado);
    }

    [Fact]
    public async Task Publica_el_estado_y_no_falla_si_github_no_responde()
    {
        var d = new Despliegue(App.Nombre, Sha, Origen.Webhook, DateTime.UtcNow);
        d.Terminar(Estado.Fallido, new string('x', 500), DateTime.UtcNow);
        var (api, servidor) = Crear(() => new(HttpStatusCode.Created));
        await api.PublicarAsync(App, d, default);
        var cuerpo = JsonDocument.Parse(servidor.Cuerpo!).RootElement;
        Assert.Equal(
            ("failure", "zerodeployer/tienda", 140),
            (
                cuerpo.GetProperty("state").GetString(),
                cuerpo.GetProperty("context").GetString(),
                cuerpo.GetProperty("description").GetString()!.Length
            )
        );

        await Crear(() => throw new HttpRequestException()).Api.PublicarAsync(App, d, default);
        await Crear(() => new(HttpStatusCode.Forbidden)).Api.PublicarAsync(App, d, default);
        (api, servidor) = Crear(() => new(HttpStatusCode.Created));
        await api.PublicarAsync((Opciones with { PublicarEstado = false }).Crear(), d, default);
        Assert.Null(servidor.Peticion);
    }
}

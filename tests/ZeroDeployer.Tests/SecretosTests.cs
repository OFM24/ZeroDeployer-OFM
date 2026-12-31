using System.Net;
using Microsoft.Extensions.Configuration;
using ZeroDeployer.Api;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class SecretosTests
{
    private static string? Resolver(string texto)
    {
        var configuracion = new ConfigurationManager();
        configuracion.AddInMemoryCollection(new Dictionary<string, string?> { ["Aplicaciones:0:X"] = texto, ["Otra"] = "${NO_EXISTE}" });
        Secretos.Resolver(configuracion, "Aplicaciones", n =>
            n switch
            {
                "CLAVE" => "a$1${b}",
                "VACIA" => "",
                _ => null,
            }
        );
        return configuracion["Aplicaciones:0:X"];
    }

    [Theory]
    [InlineData("Password=${CLAVE};x", "Password=a$1${b};x")] // El valor se copia tal cual, sin volver a interpretarlo.
    [InlineData("${VACIA}", "")]
    [InlineData("$${CLAVE}", "${CLAVE}")]
    [InlineData("$HOME $", "$HOME $")]
    public void Sustituye_las_referencias(string texto, string esperado) => Assert.Equal(esperado, Resolver(texto));

    [Fact]
    public void Si_falta_una_dice_cual() =>
        Assert.Contains("NO_EXISTE", Assert.Throws<DominioException>(() => Resolver("${NO_EXISTE}")).Message);

    private sealed class Servidor(HttpStatusCode codigo, string cuerpo) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage peticion, CancellationToken ct)
        {
            Assert.Equal(
                ("https://config.example.com/api/v1/config", "k"),
                (peticion.RequestUri!.ToString(), peticion.Headers.GetValues("X-Api-Key").Single())
            );
            return Task.FromResult(new HttpResponseMessage(codigo) { Content = new StringContent(cuerpo) });
        }
    }

    private static Task<IReadOnlyDictionary<string, string>> LeerAsync(HttpStatusCode codigo, string cuerpo) =>
        new Api.Adaptadores.AppConfig(new HttpClient(new Servidor(codigo, cuerpo))).ObtenerAsync(
            (Ejemplos.Tienda with { AppConfigUrl = "https://config.example.com/", AppConfigKey = "k" }).Crear(),
            default
        );

    [Fact]
    public async Task Convierte_la_configuracion_en_variables()
    {
        var v = await LeerAsync(
            HttpStatusCode.OK,
            """{"valores":{"Correo:Servidor":"smtp","Activo":true,"N":1.50,"Nada":null,"Lista":["a",{"B":2}]},"flags":{"f":true}}"""
        );
        Assert.Equal(
            new Dictionary<string, string>
            {
                ["Correo__Servidor"] = "smtp",
                ["Activo"] = "true",
                ["N"] = "1.50",
                ["Lista__0"] = "a",
                ["Lista__1__B"] = "2",
            },
            v
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", "rechazado")]
    [InlineData(HttpStatusCode.BadGateway, "", "502")]
    [InlineData(HttpStatusCode.OK, "<secreto>", "no es una configuración")]
    [InlineData(HttpStatusCode.OK, "[]", "no es una configuración")]
    public async Task Explica_los_errores_sin_mostrar_el_contenido(HttpStatusCode codigo, string cuerpo, string esperado)
    {
        var error = (await Assert.ThrowsAsync<OperacionException>(() => LeerAsync(codigo, cuerpo))).Message;
        Assert.Contains(esperado, error);
        Assert.DoesNotContain("secreto", error);
    }
}

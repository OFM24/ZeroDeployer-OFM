using System.Security.Cryptography;
using System.Text;
using ZeroDeployer.Api.Adaptadores;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Tests;

public class WebhookGitHubTests
{
    private const string Secreto = "secreto-de-prueba-de-32-caracteres";
    private static readonly string Sha = new('a', 40);
    private static readonly Aplicacion App = Ejemplos.Tienda.Crear();

    private static WebhookGitHub Crear(string secreto = Secreto)
    {
        var servidor = new ServidorFalso();
        return new(new SolicitarDespliegue([App], new Cola([App], servidor, TimeProvider.System), servidor), secreto);
    }

    private static string Firmar(string cuerpo) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secreto), Encoding.UTF8.GetBytes(cuerpo)));

    private static string Push(string referencia, string sha) =>
        $$"""{"ref":"{{referencia}}","after":"{{sha}}","repository":{"full_name":"OFM/tienda"} }""";

    private static RespuestaWebhook Enviar(string cuerpo, string? firma = null, string evento = "push") =>
        Crear().Recibir(Encoding.UTF8.GetBytes(cuerpo), firma ?? Firmar(cuerpo), evento);

    [Fact]
    public void Un_push_firmado_a_la_rama_configurada_se_encola()
    {
        var respuesta = Enviar(Push("refs/heads/main", Sha));
        Assert.Equal(ResultadoWebhook.Encolado, respuesta.Resultado);
        Assert.Equal((Sha, Origen.Webhook), (Assert.Single(respuesta.Despliegues).Sha.Valor, respuesta.Despliegues[0].Origen));
    }

    [Fact]
    public void Admite_repositorios_con_sha256()
    {
        var sha = new string('b', 64);
        Assert.Equal(sha, Assert.Single(Enviar(Push("refs/heads/main", sha)).Despliegues).Sha.Valor);
    }

    [Fact]
    public void Ignora_otras_ramas_etiquetas_ramas_borradas_y_otros_eventos()
    {
        foreach (
            var respuesta in new[]
            {
                Enviar(Push("refs/heads/otra", Sha)),
                Enviar(Push("refs/tags/main", Sha)),
                Enviar(Push("refs/heads/main", new string('0', 40))),
                Enviar(Push("refs/heads/main", Sha), evento: "ping"),
            }
        )
            Assert.Equal(ResultadoWebhook.Ignorado, respuesta.Resultado);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sha256=")]
    [InlineData("sha256=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256=zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz")]
    [InlineData("sha1=0000000000000000000000000000000000000000000000000000000000000000")]
    public void Rechaza_una_firma_que_no_corresponde(string firma) =>
        Assert.Equal(ResultadoWebhook.FirmaNoValida, Enviar(Push("refs/heads/main", Sha), firma).Resultado);

    [Fact]
    public void Rechaza_una_peticion_sin_firma() =>
        Assert.Equal(ResultadoWebhook.FirmaNoValida, Crear().Recibir("{}"u8, null, "push").Resultado);

    [Theory]
    [InlineData("payload=%7B%7D")] // Webhook configurado como formulario.
    [InlineData("{}")]
    [InlineData("[]")]
    public void Avisa_si_el_contenido_no_es_un_push(string cuerpo) =>
        Assert.Equal(ResultadoWebhook.ContenidoNoValido, Enviar(cuerpo).Resultado);

    [Fact]
    public void Un_commit_mal_formado_no_llega_a_los_casos_de_uso() =>
        Assert.Equal(ResultadoWebhook.ContenidoNoValido, Enviar(Push("refs/heads/main", "--upload-pack=x")).Resultado);

    [Fact]
    public void Coincide_con_el_ejemplo_de_la_documentacion_de_github() =>
        Assert.Equal(
            ResultadoWebhook.Ignorado,
            Crear("It's a Secret to Everybody")
                .Recibir("Hello, World!"u8, "sha256=757107ea0eb2509fc211221cce984b8a37570b6d7586c22c46f4379c8b043e17", "ping")
                .Resultado
        );
}

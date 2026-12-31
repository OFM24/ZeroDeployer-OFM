using System.Text;
using ZeroDeployer.Application;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Api.Adaptadores;

public class Git : IGit
{
    public async Task<CommitSha> PuntaAsync(Aplicacion app, CancellationToken ct)
    {
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromSeconds(60));
        string texto;
        try
        {
            texto = await GitAsync(
                "No se puede consultar el repositorio",
                app,
                ["ls-remote", "--", app.Codigo.UrlGit, "refs/heads/" + app.Codigo.Rama],
                limite.Token
            );
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OperacionException("El repositorio no responde.");
        }
        return texto.Length > 0
            ? CommitSha.Crear(texto.Split('\t')[0])
            : throw new OperacionException($"La rama '{app.Codigo.Rama}' no existe.");
    }

    public async Task<ICodigo> DescargarAsync(Aplicacion app, CommitSha sha, Action<string> log, CancellationToken ct)
    {
        var codigo = new Codigo(Directory.CreateTempSubdirectory("zerodeployer-").FullName);
        try
        {
            // Solo ese commit, sin historial. Un clone de la rama podría traer ya otro más nuevo.
            // Git no mezcla formatos: el directorio tiene que usar el mismo que el repositorio.
            await EnCodigoAsync("init", "-q", "--object-format=" + (sha.Valor.Length == 64 ? "sha256" : "sha1"));
            await EnCodigoAsync("fetch", "-q", "--depth", "1", "--", app.Codigo.UrlGit, sha.Valor);
            await EnCodigoAsync("checkout", "-q", "FETCH_HEAD");
            return codigo;
        }
        catch
        {
            codigo.Dispose();
            throw;
        }

        Task EnCodigoAsync(params string[] argumentos) =>
            GitAsync("No se puede descargar el código", app, ["-C", codigo.Directorio, .. argumentos], ct, log);
    }

    private static async Task<string> GitAsync(
        string que,
        Aplicacion app,
        string[] argumentos,
        CancellationToken ct,
        Action<string>? log = null
    )
    {
        try
        {
            return await Proceso.ExigirAsync(que, "git", argumentos, ct, Entorno(app), log);
        }
        // Es lo que dice git tanto si el token no vale como si el repositorio no existe o es privado.
        catch (OperacionException ex) when (ex.Message.Contains("could not read Username"))
        {
            throw new OperacionException(
                $"{que}: GitHub ha denegado el acceso a {app.Codigo.Repositorio}. Revisa el nombre y TokenGit.",
                ex
            );
        }
    }

    private static Dictionary<string, string> Entorno(Aplicacion app)
    {
        var entorno = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" };
        if (app.Codigo.Token is { Length: > 0 } token)
        {
            // Por el entorno: así no aparece en los argumentos, ni en la URL, ni en los errores de git.
            entorno["GIT_CONFIG_COUNT"] = "1";
            entorno["GIT_CONFIG_KEY_0"] = $"http.{new Uri(app.Codigo.UrlGit).GetLeftPart(UriPartial.Authority)}/.extraHeader";
            entorno["GIT_CONFIG_VALUE_0"] =
                "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token));
        }
        return entorno;
    }

    private sealed class Codigo(string directorio) : ICodigo
    {
        public string Directorio => directorio;

        public void Dispose()
        {
            try
            {
                Directory.Delete(directorio, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Es un directorio temporal: no merece hacer fallar el despliegue.
            }
        }
    }
}

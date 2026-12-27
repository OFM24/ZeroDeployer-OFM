using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>Despliegue blue-green. Hasta el cambio de tráfico, cualquier fallo se resuelve borrando la versión nueva: la actual no se toca.</summary>
public class Desplegar(IGit git, IContenedores contenedores, IProxy proxy, ISondaSalud sonda, IAvisos avisos, IRegistro registro, TimeProvider reloj, ILogger<Desplegar> log)
{
    /// <summary>Si se cancela (el servicio se apaga), queda sin terminar y <see cref="RecuperarAsync"/> lo retoma.</summary>
    public async Task EjecutarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        void Anotar(string linea) => registro.Anotar(despliegue.Id, linea);
        void Avanzar(Estado estado, Color? color = null)
        {
            despliegue.Avanzar(estado, color);
            registro.Guardar(despliegue);
            Anotar($"== {estado}");
            log.LogInformation("{App} {Sha}: {Estado}", app.Nombre, despliegue.Sha.Corto, estado);
        }
        void Terminar(Estado estado, string? motivo)
        {
            despliegue.Terminar(estado, motivo, reloj.GetUtcNow().UtcDateTime);
            registro.Guardar(despliegue);
            Anotar($"== {estado}{(motivo is null ? "" : ": " + motivo)}");
            log.LogInformation("{App} {Sha}: {Estado} {Motivo}", app.Nombre, despliegue.Sha.Corto, estado, motivo);
        }

        Color? nuevo = null; // Con valor desde que puede existir su contenedor.
        try
        {
            var actual = await proxy.ActivoAsync(app, ct);
            if (despliegue.Origen == Origen.Webhook)
            {
                // Un webhook repetido o desordenado, aunque esté bien firmado, no debe devolver a producción un commit antiguo.
                var punta = await git.PuntaAsync(app, ct);
                if (punta != despliegue.Sha) { Terminar(Estado.Cancelado, $"La rama ya está en {punta.Corto}."); return; }
                if (actual is { } a && await contenedores.BuscarAsync(app, a, ct) is { EnMarcha: true } enUso && enUso.Sha == despliegue.Sha) { Terminar(Estado.Cancelado, "Ese commit ya está desplegado."); return; }
            }

            Avanzar(Estado.Construyendo);
            if (await contenedores.ExisteImagenAsync(app, despliegue.Sha, ct)) Anotar("La imagen ya existe: se reutiliza.");
            else
            {
                using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limite.CancelAfter(TimeSpan.FromMinutes(app.BuildTimeoutMinutos));
                try
                {
                    using var codigo = await git.DescargarAsync(app, despliegue.Sha, Anotar, limite.Token);
                    await contenedores.ConstruirAsync(app, despliegue.Sha, codigo.Directorio, Anotar, limite.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new OperacionException($"El build ha superado los {app.BuildTimeoutMinutos} minutos."); }
            }

            var destino = actual?.Otro() ?? Color.Blue;
            Avanzar(Estado.Arrancando, destino);
            nuevo = destino;
            await contenedores.ArrancarAsync(app, destino, despliegue.Sha, ct);

            Avanzar(Estado.Verificando);
            await VerificarAsync(app, destino, Anotar, ct);
            await contenedores.ConsolidarAsync(app, destino, ct);

            Avanzar(Estado.CambiandoTrafico);
            try { await proxy.CambiarAsync(app, destino, ct); }
            catch (OperacionException) when (!ct.IsCancellationRequested)
            {
                // Puede haberse aplicado aunque se perdiera la respuesta.
                if (await proxy.ActivoAsync(app, ct) != destino) throw;
            }

            // A partir de aquí la versión nueva está en producción: ya nada puede contar como fallo ni borrarla.
            Avanzar(Estado.Drenando);
            string? pega = null;
            try
            {
                if (actual is { } antiguo)
                {
                    Anotar($"Esperando {app.DrenajeSegundos} s a que {antiguo} termine sus peticiones.");
                    await Task.Delay(TimeSpan.FromSeconds(app.DrenajeSegundos), reloj, ct);
                    await contenedores.RetirarAsync(app, antiguo, ct);
                }
                await contenedores.LimpiarImagenesAsync(app, despliegue.Sha, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "{App}: no se ha podido limpiar la versión antigua", app.Nombre);
                pega = "En producción, pero no se ha podido limpiar la versión antigua: " + ex.Message;
            }
            Terminar(Estado.Completado, pega);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var motivo = ex is OperacionException ? ex.Message : "Error inesperado. Mira el log del servicio.";
            if (ex is not OperacionException) log.LogError(ex, "{App}: error inesperado en el despliegue {Id}", app.Nombre, despliegue.Id);
            if (nuevo is { } color) await DescartarAsync(app, color, Anotar, ct);
            Terminar(Estado.Fallido, motivo);
            await avisos.AvisarFalloAsync(despliegue, motivo);
        }
    }

    /// <summary>
    /// Al arrancar: devuelve la ruta a una aplicación que la haya perdido, borra lo que dejó a medias un despliegue interrumpido
    /// y devuelve el que hay que repetir, si lo hay.
    /// </summary>
    public async Task<Despliegue?> RecuperarAsync(Aplicacion app, CancellationToken ct)
    {
        var activo = await proxy.ActivoAsync(app, ct);
        if (activo is null)
        {
            var enMarcha = new List<Color>();
            foreach (var color in Enum.GetValues<Color>())
                if (await contenedores.BuscarAsync(app, color, ct) is { EnMarcha: true }) enMarcha.Add(color);
            if (enMarcha is [var unico] && await sonda.ProbarAsync(app, unico, ct) is null)
            {
                log.LogWarning("{App}: el proxy no tenía su ruta; se restaura hacia {Color}", app.Nombre, unico);
                await proxy.CambiarAsync(app, unico, ct);
                activo = unico;
            }
        }
        else await contenedores.RetirarAsync(app, activo.Value.Otro(), ct);

        var interrumpidos = registro.SinTerminar().Where(d => d.Aplicacion == app.Nombre).OrderBy(d => d.Id).ToList();
        var shaActivo = activo is { } c ? (await contenedores.BuscarAsync(app, c, ct))?.Sha : null;
        foreach (var despliegue in interrumpidos)
        {
            var enProduccion = despliegue.Color == activo && despliegue.Sha == shaActivo && despliegue.Estado >= Estado.CambiandoTrafico;
            despliegue.Terminar(enProduccion ? Estado.Completado : Estado.Cancelado, "El servicio se reinició durante el despliegue.", reloj.GetUtcNow().UtcDateTime);
            registro.Guardar(despliegue);
        }
        return interrumpidos.LastOrDefault(d => d.Estado == Estado.Cancelado) is { } ultimo && ultimo == interrumpidos[^1] ? ultimo : null;
    }

    private async Task VerificarAsync(Aplicacion app, Color color, Action<string> anotar, CancellationToken ct)
    {
        var inicio = reloj.GetTimestamp();
        while (true)
        {
            var fallo = await sonda.ProbarAsync(app, color, ct);
            anotar($"{app.RutaSalud}: {fallo ?? "200 OK"}");
            if (fallo is null) return;
            if (await contenedores.BuscarAsync(app, color, ct) is not { EnMarcha: true }) throw new OperacionException("El contenedor nuevo se ha parado al arrancar.");
            if (reloj.GetElapsedTime(inicio).TotalSeconds + app.SaludIntervaloSegundos > app.SaludTimeoutSegundos)
                throw new OperacionException($"{app.RutaSalud} no ha respondido 200 en {app.SaludTimeoutSegundos} s. Último intento: {fallo}");
            await Task.Delay(TimeSpan.FromSeconds(app.SaludIntervaloSegundos), reloj, ct);
        }
    }

    private async Task DescartarAsync(Aplicacion app, Color color, Action<string> anotar, CancellationToken ct)
    {
        try
        {
            // El cambio de tráfico pudo aplicarse aunque diera error (respuesta perdida). Ante la duda no se borra nada.
            if (await proxy.ActivoAsync(app, ct) == color)
            {
                anotar($"{color} está recibiendo tráfico: no se borra.");
                return;
            }
            anotar($"-- Logs de {color}\n{await contenedores.LogsAsync(app, color, ct)}\n--");
            await contenedores.RetirarAsync(app, color, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{App}: no se ha podido descartar {Color}", app.Nombre, color);
            anotar($"No se ha podido borrar {color}: {ex.Message}");
        }
    }
}

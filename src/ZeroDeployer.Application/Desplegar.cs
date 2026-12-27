using Microsoft.Extensions.Logging;
using ZeroDeployer.Domain;

namespace ZeroDeployer.Application;

/// <summary>
/// Despliegue blue-green. Hasta el cambio de tráfico, cualquier fallo se resuelve borrando la versión nueva: la actual no se toca.
/// Durante el drenaje, si la nueva deja de estar sana, el tráfico vuelve a la anterior.
/// </summary>
public class Desplegar(IGit git, ITests tests, IEstadoCommit estadoCommit, IVariables variables, IContenedores contenedores, IProxy proxy, ISondaSalud sonda, IAvisos avisos, IRegistro registro, TurnosBuild turnos, TimeProvider reloj, ILogger<Desplegar> log)
{
    private const int FallosParaRevertir = 3;

    /// <summary>Si se cancela (el servicio se apaga), queda sin terminar y <see cref="RecuperarAsync"/> lo retoma.</summary>
    public async Task EjecutarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        await IntentarAsync(app, despliegue, ct);
        if (despliegue.Estado == Estado.Cancelado) return; // No ha construido nada.
        try { await contenedores.LimpiarCacheAsync(ct); }
        catch (OperacionException ex) { log.LogWarning("No se ha podido limpiar la caché de build: {Error}", ex.Message); }
    }

    private async Task IntentarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        void Anotar(string linea) => registro.Anotar(despliegue.Id, linea);
        void AnotarSalida(string linea) => registro.AnotarSalida(despliegue.Id, linea);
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

            if (app.EsperarTests && despliegue.Origen == Origen.Webhook)
            {
                Avanzar(Estado.EsperandoTests);
                await estadoCommit.PublicarAsync(app, despliegue, ct);
                if (await EsperarTestsAsync(app, despliegue.Sha, Anotar, ct) is { } punta)
                {
                    Terminar(Estado.Cancelado, $"La rama ya está en {punta.Corto}.");
                    await estadoCommit.PublicarAsync(app, despliegue, ct);
                    return;
                }
            }

            Avanzar(Estado.Construyendo);
            await estadoCommit.PublicarAsync(app, despliegue, ct);
            if (await contenedores.ExisteImagenAsync(app, despliegue.Sha, ct)) Anotar("La imagen ya existe: se reutiliza.");
            else
            {
                using var turno = await turnos.OcuparAsync(() => Anotar("Esperando a que terminen otros builds."), ct);
                using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limite.CancelAfter(TimeSpan.FromMinutes(app.BuildTimeoutMinutos));
                try
                {
                    using var codigo = await git.DescargarAsync(app, despliegue.Sha, AnotarSalida, limite.Token);
                    await contenedores.ConstruirAsync(app, despliegue.Sha, codigo.Directorio, AnotarSalida, limite.Token);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new OperacionException($"El build ha superado los {app.BuildTimeoutMinutos} minutos."); }
            }

            // De aquí en adelante, para la migración y para el contenedor: los dos ven exactamente lo mismo.
            var externas = await variables.ObtenerAsync(app, ct);
            if (externas.Count > 0) Anotar($"{externas.Count} variables leídas de AppConfig.");
            var completa = app.ConVariables(externas);
            if (app.ComandoMigracion.Count > 0)
            {
                if (despliegue.Origen == Origen.Webhook || await EsLaPuntaAsync(app, despliegue.Sha, ct))
                {
                    Avanzar(Estado.Migrando);
                    await contenedores.MigrarAsync(completa, despliegue.Sha, AnotarSalida, ct);
                }
                else Anotar("Es un commit anterior: no se ejecuta la migración.");
            }

            var destino = actual?.Otro() ?? Color.Blue;
            Avanzar(Estado.Arrancando, destino);
            nuevo = destino;
            await contenedores.ArrancarAsync(completa, destino, despliegue.Sha, ct);

            Avanzar(Estado.Verificando);
            await VerificarAsync(app, destino, Anotar, ct);
            await contenedores.ConsolidarAsync(app, destino, ct);

            Avanzar(Estado.CambiandoTrafico);
            await CambiarTraficoAsync(app, destino, ct);

            // A partir de aquí la versión nueva está en producción: ya nada puede contar como fallo ni borrarla.
            Avanzar(Estado.Drenando);
            string? pega = null;
            try
            {
                if (actual is { } antiguo)
                {
                    Anotar($"Esperando {app.DrenajeSegundos} s a que {antiguo} termine sus peticiones.");
                    if (await ObservarAsync(app, destino, Anotar, ct) is { } fallo)
                    {
                        pega = $"La versión nueva ha dejado de estar sana con tráfico real: {fallo}.";
                        if (await sonda.ProbarAsync(app, antiguo, ct) is { } tampoco) pega += $" No se ha vuelto atrás porque la anterior tampoco lo está: {tampoco}.";
                        else
                        {
                            Avanzar(Estado.Revirtiendo);
                            try { await CambiarTraficoAsync(app, antiguo, ct); }
                            catch (OperacionException ex) when (!ct.IsCancellationRequested) { pega += " No se ha podido volver atrás: " + ex.Message; }
                            if (await proxy.ActivoAsync(app, ct) == antiguo)
                            {
                                await DescartarAsync(app, destino, Anotar, ct);
                                Terminar(Estado.Revertido, pega);
                                await ComunicarAsync(app, despliegue, ct);
                                return;
                            }
                        }
                    }
                    // Con la nueva enferma, la anterior se conserva: puede hacer falta para arreglarlo a mano.
                    else await contenedores.RetirarAsync(app, antiguo, ct);
                }
                await contenedores.LimpiarImagenesAsync(app, despliegue.Sha, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "{App}: no se ha podido cerrar el despliegue", app.Nombre);
                pega = pega is null ? "No se ha podido limpiar la versión antigua: " + ex.Message : $"{pega} {ex.Message}";
            }
            Terminar(Estado.Completado, pega);
            await ComunicarAsync(app, despliegue, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var motivo = ex is OperacionException or DominioException ? ex.Message : "Error inesperado. Mira el log del servicio.";
            if (ex is not (OperacionException or DominioException)) log.LogError(ex, "{App}: error inesperado en el despliegue {Id}", app.Nombre, despliegue.Id);
            if (nuevo is { } color) await DescartarAsync(app, color, Anotar, ct);
            Terminar(Estado.Fallido, motivo);
            await ComunicarAsync(app, despliegue, ct);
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

        var interrumpidos = registro.SinTerminar().Where(d => d.Aplicacion == app.Nombre).OrderBy(d => d.Id).ToList();
        // La vuelta atrás ya estaba decidida: si no llegó a aplicarse, se aplica ahora.
        if (activo is { } malo && interrumpidos.Any(d => d.Estado == Estado.Revirtiendo && d.Color == malo) && await sonda.ProbarAsync(app, malo.Otro(), ct) is null)
        {
            await CambiarTraficoAsync(app, malo.Otro(), ct);
            activo = malo.Otro();
        }
        // Si la activa no está sana, la otra puede ser la única que funciona. El siguiente despliegue la sustituirá.
        if (activo is { } atiende && await sonda.ProbarAsync(app, atiende, ct) is null) await contenedores.RetirarAsync(app, atiende.Otro(), ct);

        var shaActivo = activo is { } c ? (await contenedores.BuscarAsync(app, c, ct))?.Sha : null;
        foreach (var despliegue in interrumpidos)
        {
            var enProduccion = despliegue.Color == activo && despliegue.Sha == shaActivo && despliegue.Estado is Estado.CambiandoTrafico or Estado.Drenando or Estado.Revirtiendo;
            var final = enProduccion ? Estado.Completado : despliegue.Estado == Estado.Revirtiendo ? Estado.Revertido : Estado.Cancelado;
            despliegue.Terminar(final, "El servicio se reinició durante el despliegue.", reloj.GetUtcNow().UtcDateTime);
            registro.Guardar(despliegue);
            if (final != Estado.Cancelado) await ComunicarAsync(app, despliegue, ct);
        }
        return interrumpidos.LastOrDefault(d => d.Estado == Estado.Cancelado) is { } ultimo && ultimo == interrumpidos[^1] ? ultimo : null;
    }

    private async Task<bool> EsLaPuntaAsync(Aplicacion app, CommitSha sha, CancellationToken ct)
    {
        try { return await git.PuntaAsync(app, ct) == sha; }
        catch (OperacionException) when (!ct.IsCancellationRequested) { return false; } // Que GitHub no responda no debe impedir volver atrás.
    }

    private async Task ComunicarAsync(Aplicacion app, Despliegue despliegue, CancellationToken ct)
    {
        await avisos.AvisarAsync(despliegue);
        await estadoCommit.PublicarAsync(app, despliegue, ct);
    }

    /// <returns>Null si han pasado; si la rama ha avanzado mientras tanto, su nuevo commit.</returns>
    private async Task<CommitSha?> EsperarTestsAsync(Aplicacion app, CommitSha sha, Action<string> anotar, CancellationToken ct)
    {
        var inicio = reloj.GetTimestamp();
        ResultadoTests? anterior = null;
        while (true)
        {
            var resultado = await tests.ConsultarAsync(app, sha, ct);
            if (resultado != anterior) anotar($"Tests: {resultado.Estado} {resultado.Detalle}".TrimEnd());
            anterior = resultado;
            if (resultado.Estado == EstadoTests.Superados) return null;
            if (resultado.Estado == EstadoTests.Fallidos) throw new OperacionException($"Los tests no han pasado: {resultado.Detalle}.");
            if (reloj.GetElapsedTime(inicio).TotalMinutes >= app.TestsTimeoutMinutos)
                throw new OperacionException(resultado.Estado == EstadoTests.SinEmpezar
                    ? $"En {app.TestsTimeoutMinutos} minutos no ha aparecido ningún test para este commit."
                    : $"Los tests no han terminado en {app.TestsTimeoutMinutos} minutos: {resultado.Detalle}.");
            await Task.Delay(TimeSpan.FromSeconds(app.TestsIntervaloSegundos), reloj, ct);
            try { if (await git.PuntaAsync(app, ct) is var punta && punta != sha) return punta; }
            catch (OperacionException) when (!ct.IsCancellationRequested) { } // Un corte pasajero: se vuelve a mirar en la siguiente vuelta.
        }
    }

    private async Task CambiarTraficoAsync(Aplicacion app, Color color, CancellationToken ct)
    {
        try { await proxy.CambiarAsync(app, color, ct); }
        catch (OperacionException) when (!ct.IsCancellationRequested)
        {
            // Puede haberse aplicado aunque se perdiera la respuesta.
            if (await proxy.ActivoAsync(app, ct) != color) throw;
        }
    }

    /// <summary>Vigila la versión nueva mientras dura el drenaje.</summary>
    /// <returns>Null si ha aguantado; si no, el último fallo. Uno suelto no cuenta, pero el drenaje no acaba con uno pendiente.</returns>
    private async Task<string?> ObservarAsync(Aplicacion app, Color color, Action<string> anotar, CancellationToken ct)
    {
        var inicio = reloj.GetTimestamp();
        var fallos = 0;
        while (fallos > 0 || reloj.GetElapsedTime(inicio).TotalSeconds < app.DrenajeSegundos)
        {
            await Task.Delay(TimeSpan.FromSeconds(app.SaludIntervaloSegundos), reloj, ct);
            var fallo = await sonda.ProbarAsync(app, color, ct);
            fallos = fallo is null ? 0 : fallos + 1;
            if (fallo is not null) anotar($"{app.RutaSalud}: {fallo} ({fallos} de {FallosParaRevertir})");
            if (fallos == FallosParaRevertir) return fallo;
        }
        return null;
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

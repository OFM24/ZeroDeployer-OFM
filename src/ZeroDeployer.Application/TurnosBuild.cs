namespace ZeroDeployer.Application;

/// <summary>Los builds consumen toda la máquina: entre todas las aplicaciones solo hay unos pocos a la vez.</summary>
public sealed class TurnosBuild(int maximo) : IDisposable
{
    private readonly SemaphoreSlim _turnos = new(maximo);

    /// <summary>Espera su turno y lo ocupa hasta que se libera lo devuelto.</summary>
    public async Task<IDisposable> OcuparAsync(Action alEsperar, CancellationToken ct)
    {
        if (!_turnos.Wait(0, CancellationToken.None))
        {
            alEsperar();
            await _turnos.WaitAsync(ct);
        }
        return new Turno(_turnos);
    }

    public void Dispose() => _turnos.Dispose();

    private sealed class Turno(SemaphoreSlim turnos) : IDisposable
    {
        public void Dispose() => turnos.Release();
    }
}

import { Boton, Icono, clases } from '@ofm24/ui';
import { useEffect, useReducer, type ReactNode } from 'react';
import { Link } from 'react-router';
import { useDesplegar } from './desplegar';
import { pasosDe, type Fase } from './registro';
import { ESTADOS, corto, duracion, hace, haFallado, tardo } from './textos';
import type { Aplicacion, Despliegue, EstadoColor } from './tipos';

export function useTitulo(titulo?: string) {
  useEffect(() => {
    if (titulo) document.title = titulo + ' · ZeroDeployer';
  }, [titulo]);
}

export const Nota = ({ children }: { children: ReactNode }) => (
  <p className="nota">
    <Icono nombre="alerta" />
    <span>{children}</span>
  </p>
);
export const Vacio = ({ children }: { children: ReactNode }) => (
  <div className="vacio">
    <Icono nombre="vacio" />
    {children}
  </div>
);
export const Cargando = () => (
  <main>
    {['bajo', 'alto', 'alto'].map((t, i) => (
      <div key={i} className={'hueco sin-fondo ' + t} aria-hidden="true" />
    ))}
    <p className="suave" role="status">
      Cargando…
    </p>
  </main>
);

/** «hace 5 minutos», al día. */
export function Momento({ fecha }: { fecha: string }) {
  const [, refrescar] = useReducer((n: number) => n + 1, 0);
  useEffect(() => {
    const reloj = setInterval(refrescar, 30000);
    return () => clearInterval(reloj);
  }, []);
  return (
    <time dateTime={fecha} title={new Date(fecha).toLocaleString('es')}>
      {hace(fecha)}
    </time>
  );
}

const Marca = ({ mal, marcha, children }: { mal?: boolean; marcha?: boolean; children: ReactNode }) => (
  <span className={clases('estado', mal && 'mal', marcha && 'marcha')}>
    {mal && <Icono nombre="alerta" />}
    {children}
  </span>
);
export const EstadoDe = ({ d }: { d: Despliegue }) => (
  <Marca marcha={!d.terminado} mal={!!d.terminado && haFallado(d)}>
    {ESTADOS[d.estado] ?? d.estado}
  </Marca>
);

export function Salud({ app: a }: { app: Aplicacion }) {
  if (a.error) return <Marca mal>Estado desconocido</Marca>;
  if (!a.activo) return <Marca>Sin desplegar</Marca>;
  return a.fallo ? <Marca mal>No responde</Marca> : <Marca>Responde</Marca>;
}

export const Problema = ({ app: a }: { app: Aplicacion }) => (a.error || a.fallo) && <Nota>{a.error ?? `${a.rutaSalud}: ${a.fallo}`}</Nota>;

export const Commit = ({ sha, app }: { sha: string; app?: Aplicacion | undefined }) =>
  app?.enGitHub ? (
    <a
      className="mono"
      href={`https://github.com/${app.repositorio}/commit/${sha}`}
      target="_blank"
      rel="noopener"
      title={'Ver en GitHub: ' + sha}
    >
      {corto(sha)}
    </a>
  ) : (
    <span className="mono" title={sha}>
      {corto(sha)}
    </span>
  );

export const Colores = ({ app: a }: { app: Aplicacion }) =>
  a.colores.length > 0 && (
    <div className="colores">
      {a.colores.map(c => (
        <ColorDe key={c.color} color={c} activo={c.color === a.activo} />
      ))}
    </div>
  );

function ColorDe({ color: c, activo }: { color: EstadoColor; activo: boolean }) {
  const sinTrafico = c.sha ? 'Sin tráfico' : 'Libre';
  return (
    <div className={clases('color', c.color, c.sha && 'ocupado', activo && 'activo')}>
      <b>{c.color}</b>
      {c.sha && (
        <span className="mono" title={c.sha}>
          {corto(c.sha)}
        </span>
      )}
      <span>
        {activo ? 'Recibe el tráfico' : sinTrafico}
        {c.sha && !c.enMarcha && ', parado'}
      </span>
    </div>
  );
}

export const Direcciones = ({ app }: { app: Aplicacion }) =>
  app.direcciones.map(d => (
    <a key={d} href={d} target="_blank" rel="noopener">
      {new URL(d).host} <Icono nombre="fuera" />
    </a>
  ));

interface PropsPasos {
  d: Despliegue;
  app?: Aplicacion | undefined;
  fases?: readonly Fase[];
  breves?: boolean;
}

export const Pasos = ({ d, app, fases, breves }: PropsPasos) => (
  <ol className={clases('pasos', breves && 'breves')} aria-label="Pasos del despliegue">
    {pasosDe(d, app, fases).map(({ nombre, texto, situacion, segundos }) => (
      <li
        key={nombre}
        className={situacion === 'pendiente' ? undefined : situacion}
        aria-current={situacion === 'ahora' ? 'step' : undefined}
      >
        <span>{texto}</span>
        {segundos !== null && <span className="suave">{duracion(segundos)}</span>}
      </li>
    ))}
  </ol>
);

/** Lo que se puede hacer con un despliegue ya terminado, o vacío. `activa`: el commit que recibe el tráfico. */
function accionDe(d: Despliegue, activa?: string | null) {
  if (!d.terminado || d.sha === activa) return null;
  if (d.estado === 'Completado') return 'Volver a esta versión';
  return d.estado === 'Fallido' ? 'Reintentar' : null;
}

/** `app`: el historial es solo de esa, y se puede volver a sus versiones. */
export function Historial({
  despliegues,
  apps,
  app
}: {
  despliegues: readonly Despliegue[];
  apps: readonly Aplicacion[];
  app?: Aplicacion;
}) {
  const desplegar = useDesplegar();
  if (!despliegues.length)
    return (
      <Vacio>
        <p>Todavía no hay despliegues.</p>
        {app && <Boton onClick={() => desplegar(app, despliegues)}>Desplegar el último commit</Boton>}
      </Vacio>
    );
  const activa = app?.colores.find(c => c.color === app.activo)?.sha;
  return (
    <ol className="historial">
      {despliegues.map(d => {
        const accion = app && accionDe(d, activa);
        return (
          <li key={d.id}>
            <span>
              <EstadoDe d={d} />
            </span>
            <Commit sha={d.sha} app={apps.find(a => a.nombre === d.aplicacion)} />
            <span>
              {!app && (
                <>
                  <Link to={'/app/' + encodeURIComponent(d.aplicacion)}>{d.aplicacion}</Link>{' '}
                </>
              )}
              <span className="suave">
                {d.origen === 'Manual' ? 'A mano, ' : 'Push, '}
                <Momento fecha={d.creado} />
                {d.terminado && d.estado !== 'Cancelado' && `, tardó ${tardo(d)}`}
              </span>
            </span>
            <span className="fin">
              {accion && (
                <Boton variante="enlace" onClick={() => desplegar(app, despliegues, { sha: d.sha, titulo: accion })}>
                  {accion}
                </Boton>
              )}
              <Link to={'/despliegue/' + d.id} aria-label={`Detalle del despliegue ${corto(d.sha)}`}>
                Detalle
              </Link>
            </span>
            {d.motivo && <span className="motivo">{d.motivo}</span>}
          </li>
        );
      })}
    </ol>
  );
}

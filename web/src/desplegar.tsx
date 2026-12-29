import { Dialogo, ErrorApi, useDialogo } from '@ofm24/ui';
import { createContext, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { useNavigate } from 'react-router';
import { pedir } from './sesion';
import { corto, enCurso, leerSha } from './textos';
import type { Aplicacion, Despliegue } from './tipos';

interface Version { sha: string; titulo: string }
type Desplegar = (app: Aplicacion, lista: readonly Despliegue[], version?: Version) => void;

const Contexto = createContext<Desplegar>(() => {});
/** Abre el diálogo para desplegar la rama, un commit o, con `version`, uno ya elegido. */
export const useDesplegar = () => useContext(Contexto);

/** El diálogo vive aquí, y no junto al botón: al refrescarse los datos, el botón puede desaparecer. */
export function ConDesplegar({ children }: { children: ReactNode }) {
  const [dialogo, abrir] = useDialogo();
  return <Contexto value={(app, lista, version) => abrir(<DialogoDesplegar app={app} hayOtro={!!enCurso(lista, app.nombre)} version={version} />)}>{children}{dialogo}</Contexto>;
}

export function DialogoDesplegar({ app, hayOtro, version }: { app: Aplicacion; hayOtro: boolean; version?: Version | undefined }) {
  const navegar = useNavigate();
  return <Dialogo titulo={version ? `${version.titulo}: ${app.nombre}` : `Desplegar ${app.nombre}`} boton={version?.titulo ?? 'Desplegar'} enviar={async datos => {
    const sha = version?.sha ?? (datos.get('que') === 'sha' ? leerSha(String(datos.get('sha') ?? '')) : null);
    let nuevo: Despliegue;
    try { nuevo = await pedir<Despliegue>('POST', `/aplicaciones/${encodeURIComponent(app.nombre)}/desplegar${sha ? '?sha=' + sha : ''}`, undefined, 'El token ya no es válido.'); }
    catch (error) { throw error instanceof ErrorApi && error.estado === 0 ? new Error('No se ha podido conectar. Mira el historial antes de repetirlo: puede haberse encolado.') : error; }
    void navegar('/despliegue/' + nuevo.id);
  }}>
    {version ? <Elegida sha={version.sha} /> : <Elegir rama={app.rama} />}
    {app.esperarTests && <p className="suave">Los despliegues a mano no esperan a los tests.</p>}
    {version && version.titulo !== 'Reintentar' && <p className="suave">Volver atrás no deshace los cambios de la base de datos.</p>}
    {hayOtro && <p className="nota neutra">Hay un despliegue en marcha. Este esperará su turno y sustituirá al que ya estuviera en cola.</p>}
  </Dialogo>;
}

function Elegida({ sha }: { sha: string }) {
  const texto = useRef<HTMLParagraphElement>(null);
  useEffect(() => texto.current?.closest('form')?.querySelector<HTMLButtonElement>('[type=submit]')?.focus(), []); // Ya está todo elegido: basta con Intro.
  return <p ref={texto}>Se desplegará el commit <span className="mono">{corto(sha)}</span>. Si su imagen ya no se conserva, se reconstruye.</p>;
}

function Elegir({ rama }: { rama: string }) {
  const [concreto, setConcreto] = useState(false), campo = useRef<HTMLInputElement>(null);
  useEffect(() => { if (concreto) campo.current?.focus(); }, [concreto]);
  return <div>
    <label className="linea"><input type="radio" name="que" value="rama" checked={!concreto} onChange={() => setConcreto(false)} />Último commit de {rama}</label>
    <label className="linea"><input type="radio" name="que" value="sha" checked={concreto} onChange={() => setConcreto(true)} />Un commit concreto</label>
    <input ref={campo} className="campo-sha" name="sha" aria-label="SHA completo del commit" placeholder="SHA completo del commit" autoComplete="off" spellCheck={false} disabled={!concreto} />
  </div>;
}

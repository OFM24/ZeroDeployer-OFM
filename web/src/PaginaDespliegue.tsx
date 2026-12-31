import { Boton, Icono } from '@ofm24/ui';
import { useQuery } from '@tanstack/react-query';
import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import { consultaDetalle, noExiste, useAplicaciones } from './consultas';
import { Cargando, Commit, EstadoDe, Momento, Nota, Pasos, Vacio, useTitulo } from './piezas';
import type { Registro } from './registro';
import { ESTADOS, corto, esFallo, haFallado, tardo } from './textos';

export function PaginaDespliegue() {
  const { id = '' } = useParams();
  const { data, error } = useQuery(consultaDetalle(id));
  const d = data?.d;
  const apps = useAplicaciones(d && [d]);
  const app = apps?.find(a => a.nombre === d?.aplicacion);
  useTitulo(d && `${ESTADOS[d.estado]}: ${d.aplicacion} ${corto(d.sha)}`);
  if (noExiste(error))
    return (
      <main>
        <Vacio>
          <p>Ese despliegue no existe o ya no se conserva.</p>
          <Link to="/">Ver las aplicaciones</Link>
        </Vacio>
      </main>
    );
  if (!data || !d) return <Cargando />;
  return (
    <main className="entra">
      <div className="bloque">
        <div className="fila">
          <div className="crece">
            <Link to={'/app/' + encodeURIComponent(d.aplicacion)} className="volver">
              <Icono nombre="volver" />
              {d.aplicacion}
            </Link>
            <h1>
              Despliegue de <Commit sha={d.sha} app={app} />
            </h1>
          </div>
          <EstadoDe d={d} />
        </div>
        <p className="suave">
          {d.origen === 'Manual' ? 'Pedido a mano ' : 'Por un push, '}
          <Momento fecha={d.creado} />
          {d.color && `, en ${d.color}`}
          {d.terminado && `, tardó ${tardo(d)}`}
        </p>
        {d.motivo && (haFallado(d) ? <Nota>{d.motivo}</Nota> : <p className="nota neutra">{d.motivo}</p>)}
        <section className="panel">
          <Pasos d={d} app={app} fases={data.registro.fases} />
        </section>
      </div>
      <Log key={d.id} id={d.id} registro={data.registro} />
    </main>
  );
}

export function Log({ id, registro: { trozos } }: { id: string; registro: Registro }) {
  const caja = useRef<HTMLPreElement>(null);
  const abajo = useRef(true);
  const [copiado, setCopiado] = useState('');
  const texto = () => trozos.map(t => t.texto).join('');
  // Sigue el final, pero si has subido a leer algo no te mueve.
  useLayoutEffect(() => {
    if (abajo.current && caja.current) caja.current.scrollTop = caja.current.scrollHeight;
  }, [trozos]);
  useEffect(() => {
    if (!copiado) return;
    const reloj = setTimeout(() => setCopiado(''), 2000);
    return () => clearTimeout(reloj);
  }, [copiado]);
  async function copiar() {
    try {
      await navigator.clipboard.writeText(texto());
      setCopiado('Copiado');
    } catch {
      setCopiado('No se ha podido copiar');
    }
  }
  function descargar() {
    const url = URL.createObjectURL(new Blob([texto()], { type: 'text/plain' }));
    Object.assign(document.createElement('a'), { href: url, download: id + '.log' }).click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
  return (
    <section className="bloque">
      <div className="fila">
        <h2 className="crece">Log</h2>
        <span className="suave">Horas en UTC</span>
        <Boton onClick={copiar}>
          <Icono nombre="copiar" />
          {copiado || 'Copiar'}
        </Boton>
        <Boton onClick={descargar}>
          <Icono nombre="descargar" />
          Descargar
        </Boton>
      </div>
      <pre
        ref={caja}
        className="log"
        tabIndex={0}
        aria-label="Log del despliegue"
        onScroll={({ currentTarget: c }) => {
          abajo.current = c.scrollHeight - c.scrollTop - c.clientHeight < 40;
        }}
      >
        {trozos.map(({ texto, fase }, i) =>
          fase ? (
            <b key={i} className={esFallo(fase) ? 'mal' : undefined}>
              {texto}
            </b>
          ) : (
            texto
          )
        )}
      </pre>
    </section>
  );
}

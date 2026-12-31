import { Boton } from '@ofm24/ui';
import { Link } from 'react-router';
import { useAplicaciones, useDespliegues } from './consultas';
import { useDesplegar } from './desplegar';
import { Cargando, Colores, Direcciones, EstadoDe, Historial, Momento, Pasos, Problema, Salud, useTitulo } from './piezas';
import { corto, enCurso, resumen } from './textos';
import type { Aplicacion, Despliegue } from './tipos';

export function Inicio() {
  const lista = useDespliegues();
  const apps = useAplicaciones(lista);
  const titular = apps && lista && resumen(apps, lista);
  useTitulo(titular);
  if (!apps || !lista) return <Cargando />;
  return (
    <main className="entra">
      <h1 className="titular">{titular}</h1>
      <section className="apps sin-fondo" aria-label="Aplicaciones">
        {apps.map(a => (
          <Tarjeta key={a.nombre} app={a} lista={lista} />
        ))}
      </section>
      <section className="panel bloque">
        <h2>Últimos despliegues</h2>
        <Historial despliegues={lista.slice(0, 15)} apps={apps} />
      </section>
    </main>
  );
}

const Ultimo = ({ d }: { d: Despliegue }) => (
  <>
    <EstadoDe d={d} />
    <Link to={'/despliegue/' + d.id}>{corto(d.sha)}</Link>
    <span className="suave">
      <Momento fecha={d.creado} />
    </span>
  </>
);

function Tarjeta({ app: a, lista }: { app: Aplicacion; lista: readonly Despliegue[] }) {
  const desplegar = useDesplegar();
  const marcha = enCurso(lista, a.nombre);
  const d = marcha ?? a.ultimo;
  return (
    <article className="panel bloque">
      <div className="fila">
        <h2 className="crece">
          <Link to={'/app/' + encodeURIComponent(a.nombre)}>{a.nombre}</Link>
        </h2>
        <Salud app={a} />
      </div>
      <p className="fila suave">
        <Direcciones app={a} />
      </p>
      <Problema app={a} />
      <Colores app={a} />
      {marcha && (
        <div className="bloque">
          <Pasos d={marcha} app={a} breves />
        </div>
      )}
      <div className="fila">
        <span className="crece fila">{d ? <Ultimo d={d} /> : <span className="suave">Todavía no hay despliegues.</span>}</span>
        <Boton variante="principal" onClick={() => desplegar(a, lista)}>
          Desplegar
        </Boton>
      </div>
    </article>
  );
}

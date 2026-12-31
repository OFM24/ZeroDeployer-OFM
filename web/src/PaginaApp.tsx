import { Boton, Icono } from '@ofm24/ui';
import type { ReactNode } from 'react';
import { Link, useParams } from 'react-router';
import { useAplicaciones, useDespliegues } from './consultas';
import { useDesplegar } from './desplegar';
import { Cargando, Colores, Direcciones, Historial, Pasos, Problema, Salud, Vacio, useTitulo } from './piezas';
import { corto, enCurso } from './textos';

const Dato = ({ nombre, children }: { nombre: string; children: ReactNode }) => (
  <div>
    <dt>{nombre}</dt>
    <dd>{children}</dd>
  </div>
);

export function PaginaApp() {
  const { nombre = '' } = useParams();
  const lista = useDespliegues(nombre);
  const apps = useAplicaciones(lista);
  const desplegar = useDesplegar();
  useTitulo(nombre);
  if (!apps || !lista) return <Cargando />;
  const a = apps.find(x => x.nombre === nombre);
  if (!a)
    return (
      <main className="entra">
        <Vacio>
          <p>Esa aplicación no existe.</p>
          <Link to="/">Ver todas</Link>
        </Vacio>
      </main>
    );
  const d = enCurso(lista, nombre);
  return (
    <main className="entra">
      <div className="fila">
        <div className="crece">
          <Link to="/" className="volver">
            <Icono nombre="volver" />
            Aplicaciones
          </Link>
          <h1>{a.nombre}</h1>
        </div>
        <Salud app={a} />
        <Boton variante="principal" onClick={() => desplegar(a, lista)}>
          Desplegar
        </Boton>
      </div>
      <Problema app={a} />
      {a.colores.length > 0 && (
        <div className="grande sin-fondo">
          <Colores app={a} />
        </div>
      )}
      {d && (
        <section className="panel bloque">
          <div className="fila">
            <h2 className="crece">
              Desplegando <span className="mono">{corto(d.sha)}</span>
            </h2>
            <Link to={'/despliegue/' + d.id}>Ver el log en directo</Link>
          </div>
          <Pasos d={d} app={a} />
        </section>
      )}
      <section className="panel bloque">
        <h2>Historial</h2>
        <Historial despliegues={lista} apps={apps} app={a} />
      </section>
      <section className="panel bloque">
        <h2>Ajustes</h2>
        <dl className="datos">
          <Dato nombre="Direcciones">
            <span className="fila">
              <Direcciones app={a} />
            </span>
          </Dato>
          <Dato nombre="Repositorio">
            {a.enGitHub ? (
              <a href={'https://github.com/' + a.repositorio} target="_blank" rel="noopener">
                {a.repositorio}
              </a>
            ) : (
              a.repositorio
            )}
          </Dato>
          <Dato nombre="Rama">{a.rama}</Dato>
          <Dato nombre="Ruta de salud">{a.rutaSalud}</Dato>
          <Dato nombre="Drenaje">{a.drenajeSegundos} s</Dato>
          <Dato nombre="Límites">
            {a.memoriaMb} MB, {a.cpus} CPU
          </Dato>
          <Dato nombre="Espera a los tests">{a.esperarTests ? 'Sí' : 'No'}</Dato>
          <Dato nombre="Migraciones">{a.conMigracion ? 'Sí' : 'No'}</Dato>
        </dl>
        <p className="suave">Se cambian en aplicaciones.json, en el servidor.</p>
      </section>
    </main>
  );
}

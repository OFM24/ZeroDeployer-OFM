import { Acceso, Avisos, Boton, Campo, Formulario, Icono } from '@ofm24/ui';
import { useEffect } from 'react';
import { Link, Outlet, useLocation } from 'react-router';
import { useProblema } from './consultas';
import { ConDesplegar } from './desplegar';
import { useTitulo } from './piezas';
import { entrar, salir, useSesion } from './sesion';

export function Marco() {
  const { token, motivo } = useSesion();
  const { pathname } = useLocation();
  useEffect(() => {
    scrollTo(0, 0);
  }, [pathname]); // Con llaves: en navegadores recientes devuelve una promesa.
  return token ? <Panel /> : <Entrada motivo={motivo} />;
}

function Panel() {
  const problema = useProblema();
  return (
    <ConDesplegar>
      <header className="cabecera">
        <Link className="marca" to="/">
          <img src="/icono.svg" alt="" />
          ZeroDeployer
        </Link>
        <p className="error conexion" role="status">
          {problema}
        </p>
        <Boton variante="enlace" onClick={() => salir()}>
          <Icono nombre="salir" />
          Salir
        </Boton>
      </header>
      <Outlet />
      <Avisos />
    </ConDesplegar>
  );
}

function Entrada({ motivo }: { motivo: string }) {
  useTitulo('Entrar');
  async function enviar(datos: FormData) {
    try {
      await entrar(String(datos.get('token')).trim());
    } catch (error) {
      document.querySelector<HTMLInputElement>('[name=token]')?.select();
      throw error;
    }
  }
  const pie = (ocupado: boolean) => (
    <>
      <p>Es el TOKEN_API de tu .env. Se olvida al cerrar la pestaña.</p>
      <Boton type="submit" variante="principal" disabled={ocupado}>
        Entrar
      </Boton>
    </>
  );
  return (
    <Acceso titulo="ZeroDeployer" lema="Despliega con cada push, sin cortar el servicio.">
      <Formulario mensaje={motivo} enviar={enviar} pie={pie}>
        <Campo texto="Token de la API">
          <input name="token" type="password" required autoFocus autoComplete="current-password" />
        </Campo>
      </Formulario>
    </Acceso>
  );
}

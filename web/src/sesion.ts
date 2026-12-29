import { ErrorApi, crearApi, type Metodo } from '@ofm24/ui';
import { useSyncExternalStore } from 'react';

interface Sesion { token: string | null; motivo: string }

// sessionStorage y no una cookie: las cookies se comparten entre puertos y aquí las aplicaciones están en otros puertos del mismo equipo.
let sesion: Sesion = { token: sessionStorage.getItem('token'), motivo: '' };
const oyentes = new Set<() => void>();

function cambiar(nueva: Sesion) {
  sesion = nueva;
  if (nueva.token) sessionStorage.setItem('token', nueva.token); else sessionStorage.removeItem('token');
  oyentes.forEach(o => o());
}

export const alCambiarSesion = (oyente: () => void) => { oyentes.add(oyente); return () => { oyentes.delete(oyente); }; };
export const useSesion = () => useSyncExternalStore(alCambiarSesion, () => sesion);
export const salir = (motivo = '') => cambiar({ token: null, motivo });

async function pedirCon<T>(token: string, metodo: Metodo, ruta: string, señal?: AbortSignal) {
  try { return await crearApi({ cabeceras: () => ({ Authorization: 'Bearer ' + token }), sinConexion: 'Sin conexión con ZeroDeployer. Reintentando…' })<T>(metodo, ruta, undefined, señal); }
  catch (error) { throw error instanceof ErrorApi && error.message === `Error ${error.estado}.` ? new ErrorApi(error.estado, `ZeroDeployer ha respondido ${error.estado}.`) : error; }
}

export async function entrar(token: string) {
  try { await pedirCon(token, 'GET', '/despliegues'); }
  catch (error) { throw error instanceof ErrorApi && error.estado === 401 ? new Error('El token no es válido.') : error instanceof ErrorApi && error.estado === 0 ? new Error('No se ha podido conectar.') : error; }
  cambiar({ token, motivo: '' });
}

export async function pedir<T>(metodo: Metodo, ruta: string, señal?: AbortSignal, caducado = 'El token no es válido.') {
  const { token } = sesion;
  try { return await pedirCon<T>(token ?? '', metodo, ruta, señal); }
  catch (error) {
    // Una respuesta atrasada no debe cerrar la sesión que se haya abierto después.
    if (error instanceof ErrorApi && error.estado === 401 && token === sesion.token) salir(caducado);
    throw error;
  }
}

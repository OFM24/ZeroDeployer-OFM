import type { Aplicacion, Despliegue, Estado } from './tipos';

export const ESTADOS: Record<Estado, string> = {
  EnCola: 'En cola',
  EsperandoTests: 'Esperando tests',
  Construyendo: 'Construyendo',
  Migrando: 'Migrando',
  Arrancando: 'Arrancando',
  Verificando: 'Verificando',
  CambiandoTrafico: 'Cambiando tráfico',
  Drenando: 'Drenando',
  Revirtiendo: 'Volviendo atrás',
  Completado: 'Completado',
  Fallido: 'Fallido',
  Cancelado: 'Cancelado',
  Revertido: 'Revertido'
};

export const corto = (sha: string) => sha.slice(0, 8);
export function duracion(s: number) {
  if (s < 60) return `${Math.round(s)} s`;
  if (s < 3600) return `${Math.floor(s / 60)} min ${Math.round(s % 60)} s`;
  return `${Math.floor(s / 3600)} h ${Math.round((s % 3600) / 60)} min`;
}

const relativo = new Intl.RelativeTimeFormat('es', { numeric: 'auto' });
export function hace(fecha: string) {
  const s = (Date.parse(fecha) - Date.now()) / 1000;
  if (s > -45) return 'ahora mismo';
  if (s > -3600) return relativo.format(Math.round(s / 60), 'minute');
  if (s > -86400) return relativo.format(Math.round(s / 3600), 'hour');
  return relativo.format(Math.round(s / 86400), 'day');
}

export const esFallo = (estado: Estado) => estado === 'Fallido' || estado === 'Revertido';
export const haFallado = (d: Despliegue) => esFallo(d.estado);
export const tardo = (d: Despliegue) => (d.terminado ? duracion((Date.parse(d.terminado) - Date.parse(d.creado)) / 1000) : '');

/** El despliegue sin terminar de una aplicación. Si hay uno en marcha y otro en cola, el que está en marcha. */
export const enCurso = (lista: readonly Despliegue[], app: string) => {
  const suyos = lista.filter(d => d.aplicacion === app && !d.terminado);
  return suyos.find(d => d.estado !== 'EnCola') ?? suyos[0];
};

export function resumen(apps: readonly Aplicacion[], lista: readonly Despliegue[]) {
  const n = (x: number, uno: string, varios: string) => (x === 1 ? `1 aplicación ${uno}` : `${x} aplicaciones ${varios}`);
  const caidas = apps.filter(a => a.fallo).length;
  if (caidas) return n(caidas, 'no responde', 'no responden');
  const dudas = apps.filter(a => a.error).length;
  if (dudas) return n(dudas, 'sin datos', 'sin datos');
  const marcha = apps.filter(a => enCurso(lista, a.nombre)).length;
  if (marcha) return n(marcha, 'desplegándose', 'desplegándose');
  return apps.some(a => a.activo) ? 'Todo responde' : 'Nada desplegado todavía';
}

/** Un commit escrito a mano, ya limpio. */
export function leerSha(texto: string) {
  const sha = texto.trim().toLowerCase();
  if (!/^([0-9a-f]{40}|[0-9a-f]{64})$/.test(sha))
    throw new Error('Escribe el SHA completo: 40 caracteres, o 64 si el repositorio usa SHA-256.');
  return sha;
}

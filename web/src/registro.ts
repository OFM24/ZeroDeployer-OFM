// El log llega a trozos: cada consulta pide solo lo nuevo. De sus líneas de fase sale cuánto tardó cada paso.
import { ESTADOS } from './textos';
import type { Aplicacion, Despliegue, Estado } from './tipos';

/** `segundo`: el del día, en UTC. */
export interface Fase { estado: Estado; segundo: number }
export interface Trozo { texto: string; fase?: Estado }
/** `leido`: caracteres recibidos, para pedir a partir de ahí. */
export interface Registro { trozos: readonly Trozo[]; fases: readonly Fase[]; leido: number }

export const VACIO: Registro = { trozos: [], fases: [], leido: 0 };

/** Los trozos anteriores no cambian: al añadir no se pierde lo que se esté seleccionando. */
export function anadir(registro: Registro, texto: string): Registro {
  if (!texto) return registro;
  const trozos = [...registro.trozos], fases = [...registro.fases];
  let normal = '';
  const cerrar = () => { if (normal) trozos.push({ texto: normal }); normal = ''; };
  for (const linea of texto.split(/(?<=\n)/)) {
    const [, hora, min, s, fase = ''] = /^(\d\d):(\d\d):(\d\d) == (\w+)/.exec(linea) ?? [];
    if (!Object.hasOwn(ESTADOS, fase)) { normal += linea; continue; }
    cerrar();
    trozos.push({ texto: linea, fase: fase as Estado });
    fases.push({ estado: fase as Estado, segundo: Number(hora) * 3600 + Number(min) * 60 + Number(s) });
  }
  cerrar();
  return { trozos, fases, leido: registro.leido + texto.length };
}

const PASOS = { EnCola: 'En cola', EsperandoTests: 'Tests', Construyendo: 'Construir', Migrando: 'Migrar', Arrancando: 'Arrancar', Verificando: 'Verificar', CambiandoTrafico: 'Cambiar tráfico', Drenando: 'Drenar' } satisfies Partial<Record<Estado, string>>;
type NombrePaso = keyof typeof PASOS;
const esPaso = (e: Estado): e is NombrePaso => Object.hasOwn(PASOS, e);

export interface Paso { nombre: NombrePaso; texto: string; situacion: 'hecho' | 'ahora' | 'mal' | 'pendiente'; segundos: number | null }

/** Los pasos que no usa la aplicación no salen, salvo que hayan ocurrido. */
export function pasosDe(d: Despliegue, app?: Aplicacion, fases: readonly Fase[] = []): Paso[] {
  const nombres = (Object.keys(PASOS) as NombrePaso[]).filter(p => d.estado === p || fases.some(f => f.estado === p) ||
    (p === 'EsperandoTests' ? app?.esperarTests && d.origen === 'Webhook' : p === 'Migrando' ? app?.conMigracion : true));
  const ultimo = d.estado === 'Revirtiendo' ? 'Drenando' : esPaso(d.estado) ? d.estado : fases.map(f => f.estado).findLast(esPaso) ?? 'EnCola', hasta = nombres.indexOf(ultimo);
  return nombres.map((nombre, i) => {
    const n = fases.findIndex(f => f.estado === nombre), empieza = fases[n], acaba = fases[n + 1];
    return {
      nombre, texto: PASOS[nombre], situacion: i < hasta || d.estado === 'Completado' ? 'hecho' : i > hasta || d.estado === 'Cancelado' ? 'pendiente' : d.terminado ? 'mal' : 'ahora',
      segundos: empieza && acaba ? (acaba.segundo - empieza.segundo + 86400) % 86400 : null // Puede pasar por medianoche.
    };
  });
}

// El log llega a trozos: cada consulta pide solo lo nuevo. De sus líneas de fase sale cuánto tardó cada paso.
import { ESTADOS } from './textos';
import type { Aplicacion, Despliegue, Estado } from './tipos';

/** `segundo`: el del día, en UTC. */
export interface Fase {
  estado: Estado;
  segundo: number;
}
export interface Trozo {
  texto: string;
  fase?: Estado;
}
/** `leido`: caracteres recibidos, para pedir a partir de ahí. */
export interface Registro {
  trozos: readonly Trozo[];
  fases: readonly Fase[];
  leido: number;
}

export const VACIO: Registro = { trozos: [], fases: [], leido: 0 };

/** Los trozos anteriores no cambian: al añadir no se pierde lo que se esté seleccionando. */
export function anadir(registro: Registro, texto: string): Registro {
  if (!texto) return registro;
  const trozos = [...registro.trozos];
  const fases = [...registro.fases];
  let normal = '';
  const cerrar = () => {
    if (normal) trozos.push({ texto: normal });
    normal = '';
  };
  for (const linea of texto.split(/(?<=\n)/)) {
    const [, hora, min, s, fase = ''] = /^(\d\d):(\d\d):(\d\d) == (\w+)/.exec(linea) ?? [];
    if (!Object.hasOwn(ESTADOS, fase)) {
      normal += linea;
      continue;
    }
    cerrar();
    trozos.push({ texto: linea, fase: fase as Estado });
    fases.push({ estado: fase as Estado, segundo: Number(hora) * 3600 + Number(min) * 60 + Number(s) });
  }
  cerrar();
  return { trozos, fases, leido: registro.leido + texto.length };
}

const PASOS = {
  EnCola: 'En cola',
  EsperandoTests: 'Tests',
  Construyendo: 'Construir',
  Migrando: 'Migrar',
  Arrancando: 'Arrancar',
  Verificando: 'Verificar',
  CambiandoTrafico: 'Cambiar tráfico',
  Drenando: 'Drenar'
} satisfies Partial<Record<Estado, string>>;
type NombrePaso = keyof typeof PASOS;
const esPaso = (e: Estado): e is NombrePaso => Object.hasOwn(PASOS, e);

export interface Paso {
  nombre: NombrePaso;
  texto: string;
  situacion: 'hecho' | 'ahora' | 'mal' | 'pendiente';
  segundos: number | null;
}

/** Si ese paso forma parte del despliegue aunque todavía no haya llegado a él. */
function seEspera(paso: NombrePaso, d: Despliegue, app?: Aplicacion) {
  if (paso === 'EsperandoTests') return !!app?.esperarTests && d.origen === 'Webhook';
  if (paso === 'Migrando') return !!app?.conMigracion;
  return true;
}

/** El paso en el que está o en el que se quedó. */
function ultimoPaso(d: Despliegue, fases: readonly Fase[]): NombrePaso {
  if (d.estado === 'Revirtiendo') return 'Drenando';
  if (esPaso(d.estado)) return d.estado;
  return fases.map(f => f.estado).findLast(esPaso) ?? 'EnCola';
}

/** `distancia`: cuántos pasos va por delante del último; negativa si ya quedó atrás. */
function situacionDe(distancia: number, d: Despliegue): Paso['situacion'] {
  if (distancia < 0 || d.estado === 'Completado') return 'hecho';
  if (distancia > 0 || d.estado === 'Cancelado') return 'pendiente';
  return d.terminado ? 'mal' : 'ahora';
}

function segundosDe(paso: NombrePaso, fases: readonly Fase[]) {
  const n = fases.findIndex(f => f.estado === paso);
  const empieza = fases[n];
  const acaba = fases[n + 1];
  return empieza && acaba ? (acaba.segundo - empieza.segundo + 86400) % 86400 : null; // Puede pasar por medianoche.
}

/** Los pasos que no usa la aplicación no salen, salvo que hayan ocurrido. */
export function pasosDe(d: Despliegue, app?: Aplicacion, fases: readonly Fase[] = []): Paso[] {
  const haOcurrido = (p: NombrePaso) => d.estado === p || fases.some(f => f.estado === p);
  const nombres = (Object.keys(PASOS) as NombrePaso[]).filter(p => haOcurrido(p) || seEspera(p, d, app));
  const hasta = nombres.indexOf(ultimoPaso(d, fases));
  return nombres.map((nombre, i) => ({
    nombre,
    texto: PASOS[nombre],
    situacion: situacionDe(i - hasta, d),
    segundos: segundosDe(nombre, fases)
  }));
}

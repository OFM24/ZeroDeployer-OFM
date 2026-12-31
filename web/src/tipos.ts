// Lo que responde la API (src/ZeroDeployer.Api/Respuestas.cs). RespuestasTests falla si dejan de coincidir.
export type Color = 'Blue' | 'Green';
export type Estado =
  | 'EnCola'
  | 'EsperandoTests'
  | 'Construyendo'
  | 'Migrando'
  | 'Arrancando'
  | 'Verificando'
  | 'CambiandoTrafico'
  | 'Drenando'
  | 'Revirtiendo'
  | 'Completado'
  | 'Fallido'
  | 'Cancelado'
  | 'Revertido';

export type Origen = 'Webhook' | 'Manual';

export interface Despliegue {
  id: string;
  aplicacion: string;
  sha: string;
  origen: Origen;
  estado: Estado;
  color: Color | null;
  motivo: string | null;
  creado: string;
  /** Cuándo acabó. Vacío mientras está en marcha o en cola. */
  terminado: string | null;
  haTerminado: boolean;
}

export interface EstadoColor {
  color: Color;
  /** Vacío: ese color está libre. */
  sha: string | null;
  enMarcha: boolean;
}

export interface Aplicacion {
  nombre: string;
  repositorio: string;
  rama: string;
  rutaSalud: string;
  drenajeSegundos: number;
  memoriaMb: number;
  cpus: number;
  esperarTests: boolean;
  conMigracion: boolean;
  enGitHub: boolean;
  direcciones: string[];
  activo: Color | null;
  colores: EstadoColor[];
  /** Por qué no responde. */
  fallo: string | null;
  /** Por qué no se sabe su estado. */
  error: string | null;
  ultimo: Despliegue | null;
}

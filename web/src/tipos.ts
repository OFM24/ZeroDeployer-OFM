// Lo que responde la API (src/ZeroDeployer.Api/Program.cs).
export type Color = 'Blue' | 'Green';
export type Estado = 'EnCola' | 'EsperandoTests' | 'Construyendo' | 'Migrando' | 'Arrancando' | 'Verificando' | 'CambiandoTrafico' | 'Drenando' | 'Revirtiendo' | 'Completado' | 'Fallido' | 'Cancelado' | 'Revertido';

export interface Despliegue {
  id: string;
  aplicacion: string;
  sha: string;
  origen: 'Webhook' | 'Manual';
  estado: Estado;
  color: Color | null;
  motivo: string | null;
  creado: string;
  /** Cuándo acabó. Vacío mientras está en marcha o en cola. */
  terminado: string | null;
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
  colores: { color: Color; sha: string | null; enMarcha: boolean }[];
  /** Por qué no responde. */
  fallo: string | null;
  /** Por qué no se sabe su estado. */
  error: string | null;
  ultimo: Despliegue | null;
}

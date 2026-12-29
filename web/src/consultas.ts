import { ErrorApi } from '@ofm24/ui';
import { QueryClient, queryOptions, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useSyncExternalStore } from 'react';
import { VACIO, anadir, type Registro } from './registro';
import { alCambiarSesion, pedir } from './sesion';
import type { Aplicacion, Despliegue } from './tipos';

// Sin reintentos: ya se vuelve a preguntar cada poco. Con la pestaña oculta se para, y al volver pregunta al momento.
export const cliente = new QueryClient({ defaultOptions: { queries: { retry: false, networkMode: 'always', refetchOnWindowFocus: 'always' } } });
alCambiarSesion(() => cliente.clear());

const cadencia = (vistos?: readonly Despliegue[]) => vistos?.some(d => !d.terminado) ? 1500 : 5000;
export const noExiste = (error: unknown) => error instanceof ErrorApi && error.estado === 404;

export const useDespliegues = (aplicacion?: string) => useQuery({
  queryKey: ['despliegues', aplicacion ?? ''],
  queryFn: ({ signal }) => pedir<Despliegue[]>('GET', '/despliegues' + (aplicacion ? '?aplicacion=' + encodeURIComponent(aplicacion) : ''), signal),
  refetchInterval: q => cadencia(q.state.data)
}).data;

/** Aparte: con una aplicación caída tarda unos segundos en contestar, y no debe frenar lo demás. Se adelanta si cambia algún despliegue. */
export function useAplicaciones(vistos?: readonly Despliegue[]) {
  const cache = useQueryClient(), firma = vistos?.map(d => d.id + d.estado).join();
  useEffect(() => { if (firma !== undefined) void cache.invalidateQueries({ queryKey: ['aplicaciones'] }, { cancelRefetch: false }); }, [cache, firma]);
  return useQuery({ queryKey: ['aplicaciones'], queryFn: ({ signal }) => pedir<Aplicacion[]>('GET', '/aplicaciones', signal), refetchInterval: 10000 }).data;
}

export interface Detalle { d: Despliegue; registro: Registro }

export const consultaDetalle = (id: string) => queryOptions({
  queryKey: ['despliegue', id],
  queryFn: async ({ client, signal }): Promise<Detalle> => {
    // Primero el estado: si ya ha terminado, el log que se lee después está completo.
    const d = await pedir<Despliegue>('GET', '/despliegues/' + encodeURIComponent(id), signal), antes = client.getQueryData<Detalle>(['despliegue', id])?.registro ?? VACIO;
    return { d, registro: anadir(antes, await pedir<string>('GET', `/despliegues/${d.id}/log?desde=${antes.leido}`, signal)) };
  },
  refetchInterval: q => noExiste(q.state.error) ? false : cadencia(q.state.data && [q.state.data.d])
});

/** Por qué no se puede leer lo que hay en pantalla, o vacío. */
export function useProblema() {
  const cache = useQueryClient().getQueryCache();
  return useSyncExternalStore(useCallback(avisar => cache.subscribe(avisar), [cache]),
    () => cache.getAll().find(q => q.isActive() && q.state.error && !noExiste(q.state.error))?.state.error?.message ?? '');
}

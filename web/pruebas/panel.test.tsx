import { QueryClientProvider } from '@tanstack/react-query';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router';
import { beforeEach, expect, test, vi } from 'vitest';
import { Inicio } from '../src/Inicio';
import { Marco } from '../src/Marco';
import { PaginaApp } from '../src/PaginaApp';
import { Log, PaginaDespliegue } from '../src/PaginaDespliegue';
import { cliente } from '../src/consultas';
import { VACIO, anadir, pasosDe } from '../src/registro';
import { entrar, salir } from '../src/sesion';
import { duracion, enCurso, leerSha, resumen } from '../src/textos';
import type { Aplicacion, Despliegue } from '../src/tipos';

const SHA = 'a'.repeat(40);
const despliegue = (cambios: Partial<Despliegue> = {}): Despliegue => ({
  id: '1',
  aplicacion: 'demo',
  sha: SHA,
  origen: 'Webhook',
  estado: 'Completado',
  color: 'Blue',
  motivo: null,
  creado: '2026-01-01T10:00:00Z',
  terminado: '2026-01-01T10:01:05Z',
  haTerminado: cambios.terminado !== null,
  ...cambios
});
const app: Aplicacion = {
  nombre: 'demo',
  repositorio: 'ofm/demo',
  rama: 'main',
  rutaSalud: '/health',
  drenajeSegundos: 5,
  memoriaMb: 200,
  cpus: 1,
  esperarTests: false,
  conMigracion: false,
  enGitHub: true,
  direcciones: ['http://demo.localhost'],
  activo: 'Blue',
  colores: [
    { color: 'Blue', sha: SHA, enMarcha: true },
    { color: 'Green', sha: null, enMarcha: false }
  ],
  fallo: null,
  error: null,
  ultimo: null
};

test('el log se añade sin tocar lo anterior y da las fases', () => {
  const uno = anadir(VACIO, '10:00:00 == EnCola\n10:00:02 == Construyendo\nPaso 1\n');
  const dos = anadir(uno, 'Paso 2\n10:00:30 == Fallido: roto\n12:00:00 == Otra cosa\n');
  expect(uno.fases).toEqual([
    { estado: 'EnCola', segundo: 36000 },
    { estado: 'Construyendo', segundo: 36002 }
  ]);
  expect(dos.trozos.slice(0, 3)).toEqual(uno.trozos);
  expect(dos.trozos.slice(3)).toEqual([
    { texto: 'Paso 2\n' },
    { texto: '10:00:30 == Fallido: roto\n', fase: 'Fallido' },
    { texto: '12:00:00 == Otra cosa\n' }
  ]);
  expect(dos.leido).toBe(dos.trozos.map(t => t.texto).join('').length);
  expect(anadir(dos, '')).toBe(dos);
});

test('los pasos: los que no usa no salen, y duran lo que dice el log aunque pase la medianoche', () => {
  const ver = (d: Despliegue, a = app, log = '') => pasosDe(d, a, anadir(VACIO, log).fases).map(p => [p.texto, p.situacion, p.segundos]);
  expect(ver(despliegue()).map(p => p[0])).toEqual(['En cola', 'Construir', 'Arrancar', 'Verificar', 'Cambiar tráfico', 'Drenar']);
  expect(ver(despliegue({ estado: 'EnCola', terminado: null }), { ...app, esperarTests: true, conMigracion: true }).map(p => p[0])).toEqual(
    ['En cola', 'Tests', 'Construir', 'Migrar', 'Arrancar', 'Verificar', 'Cambiar tráfico', 'Drenar']
  );
  expect(
    ver(despliegue({ estado: 'Fallido' }), app, '23:59:58 == EnCola\n23:59:59 == Construyendo\n00:00:09 == Fallido\n').slice(0, 3)
  ).toEqual([
    ['En cola', 'hecho', 1],
    ['Construir', 'mal', 10],
    ['Arrancar', 'pendiente', null]
  ]);
  expect(ver(despliegue({ estado: 'Cancelado' }))[0]).toEqual(['En cola', 'pendiente', null]);
  expect(ver(despliegue({ estado: 'Revirtiendo', terminado: null })).at(-1)).toEqual(['Drenar', 'ahora', null]);
  expect([5, 65, 3700].map(duracion)).toEqual(['5 s', '1 min 5 s', '1 h 2 min']);
});

test('el resumen, lo que está en curso y el SHA', () => {
  const cola = despliegue({ id: '3', estado: 'EnCola', terminado: null });
  const marcha = despliegue({ id: '2', estado: 'Construyendo', terminado: null });
  expect(enCurso([cola, marcha], 'demo')).toBe(marcha);
  expect(enCurso([cola], 'demo')).toBe(cola);
  expect(resumen([app], [])).toBe('Todo responde');
  expect(resumen([app], [marcha])).toBe('1 aplicación desplegándose');
  expect(
    resumen(
      [
        { ...app, fallo: '503' },
        { ...app, fallo: '503' }
      ],
      [marcha]
    )
  ).toBe('2 aplicaciones no responden');
  expect(leerSha(` ${'A'.repeat(40)} `)).toBe(SHA);
  expect(() => leerSha('abc123')).toThrow('Escribe el SHA completo');
});

test('el log sigue el final salvo que hayas subido a leer', () => {
  const uno = anadir(VACIO, 'una\n');
  const { container, rerender } = render(<Log id="1" registro={uno} />);
  const caja = container.querySelector('pre')!;
  Object.defineProperties(caja, { scrollHeight: { configurable: true, value: 1000 }, clientHeight: { configurable: true, value: 100 } });
  const dos = anadir(uno, 'dos\n');
  rerender(<Log id="1" registro={dos} />);
  expect(caja.scrollTop).toBe(1000);
  caja.scrollTop = 300;
  fireEvent.scroll(caja);
  rerender(<Log id="1" registro={anadir(dos, 'tres\n')} />);
  expect(caja.scrollTop).toBe(300);
  expect(caja.textContent).toBe('una\ndos\ntres\n');
});

// ---------- El panel entero, con un servidor de mentira ----------

let respuestas: Record<string, (ruta: URL) => Response>;
const json = (cuerpo: unknown, estado = 200) =>
  new Response(JSON.stringify(cuerpo), { status: estado, headers: { 'content-type': 'application/json' } });
const servidor = vi.fn(async (ruta: string, opciones: RequestInit) => {
  const url = new URL(ruta, 'http://x');
  if (new Headers(opciones.headers).get('Authorization') !== 'Bearer bueno') return json({ detail: 'Falta el token o no es válido.' }, 401);
  return respuestas[`${opciones.method} ${url.pathname}`]?.(url) ?? json({}, 404);
});
beforeEach(() => {
  vi.stubGlobal('fetch', servidor);
  vi.stubGlobal('scrollTo', async () => {}); // Como los navegadores recientes.
  servidor.mockClear();
  salir();
  respuestas = { 'GET /api/despliegues': () => json([despliegue()]), 'GET /api/aplicaciones': () => json([app]) };
});
const abrir = (ruta = '/') =>
  render(
    <QueryClientProvider client={cliente}>
      <MemoryRouter initialEntries={[ruta]}>
        <Routes>
          <Route element={<Marco />}>
            <Route path="/app/:nombre" element={<PaginaApp />} />
            <Route path="/despliegue/:id" element={<PaginaDespliegue />} />
            <Route path="*" element={<Inicio />} />
          </Route>
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  );

test('entra con el token, y si caduca vuelve a pedirlo', async () => {
  abrir();
  const campo = screen.getByLabelText('Token de la API');
  await userEvent.type(campo, 'malo{Enter}');
  await waitFor(() => expect(screen.getByRole('alert').textContent).toBe('El token no es válido.'));
  await userEvent.clear(campo);
  await userEvent.type(campo, ' bueno {Enter}');
  expect(await screen.findByText('Todo responde')).toBeTruthy();
  expect([sessionStorage.getItem('token'), document.cookie, document.title]).toEqual(['bueno', '', 'Todo responde · ZeroDeployer']);
  respuestas['GET /api/despliegues'] = () => json({ detail: 'Falta el token o no es válido.' }, 401);
  await act(() => cliente.refetchQueries({ queryKey: ['despliegues'] }));
  expect((await screen.findByRole('alert')).textContent).toBe('El token no es válido.');
  expect(sessionStorage.getItem('token')).toBeNull();
});

test('pide solo lo nuevo del log, y avisa si se corta sin perder lo leído', async () => {
  let log = '10:00:00 == Construyendo\nñ\n';
  let d = despliegue({ estado: 'Construyendo', terminado: null });
  respuestas['GET /api/despliegues/1'] = () => json(d);
  respuestas['GET /api/despliegues/1/log'] = url =>
    new Response(log.slice(Number(url.searchParams.get('desde'))), { headers: { 'content-type': 'text/plain; charset=utf-8' } });
  await entrar('bueno');
  abrir('/despliegue/1');
  const caja = await screen.findByLabelText('Log del despliegue');
  const leido = log.length;
  log += '10:00:07 == Completado\n';
  d = despliegue();
  await act(() => cliente.refetchQueries({ queryKey: ['despliegue'] }));
  await waitFor(() => expect(caja.textContent).toBe(log));
  expect(
    servidor.mock.calls
      .map(c => c[0])
      .filter(r => r.includes('/log'))
      .slice(0, 2)
  ).toEqual(['/api/despliegues/1/log?desde=0', `/api/despliegues/1/log?desde=${leido}`]);
  expect(screen.getByText('7 s')).toBeTruthy();
  servidor.mockRejectedValue(new TypeError());
  await act(() => cliente.refetchQueries({ queryKey: ['despliegue'] }));
  expect(await screen.findByText('Sin conexión con ZeroDeployer. Reintentando…')).toBeTruthy();
  expect(caja.textContent).toBe(log);
  servidor.mockReset();
});

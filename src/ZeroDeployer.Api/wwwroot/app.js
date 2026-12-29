// Panel de ZeroDeployer. Todo lo que llega de la API se escribe como texto, nunca como HTML: los logs los escriben las aplicaciones.
const $ = s => document.querySelector(s), vista = $('#vista');
const PASOS = { EnCola: 'En cola', EsperandoTests: 'Tests', Construyendo: 'Construir', Migrando: 'Migrar', Arrancando: 'Arrancar', Verificando: 'Verificar', CambiandoTrafico: 'Cambiar tráfico', Drenando: 'Drenar' };
const ESTADOS = { EnCola: 'En cola', EsperandoTests: 'Esperando tests', Construyendo: 'Construyendo', Migrando: 'Migrando', Arrancando: 'Arrancando', Verificando: 'Verificando', CambiandoTrafico: 'Cambiando tráfico', Drenando: 'Drenando', Revirtiendo: 'Volviendo atrás', Completado: 'Completado', Fallido: 'Fallido', Cancelado: 'Cancelado', Revertido: 'Revertido' };

// sessionStorage y no una cookie: las cookies se comparten entre puertos y aquí las aplicaciones están en otros puertos del mismo equipo.
let token = sessionStorage.getItem('token');
let apps = null, lista = null, detalle = null, pagina = {}, turno = 0, reloj, pidiendoApps = false, appsLeidas = 0, firma = '', pintado = '', recienLlegado = false;

// ---------- Utilidades ----------
function h(tipo, props = {}, ...hijos) {
  const e = document.createElement(tipo);
  for (const [k, v] of Object.entries(props)) {
    if (v == null || v === false) continue;
    if (k.startsWith('on')) e.addEventListener(k.slice(2), v); else e.setAttribute(k === 'clase' ? 'class' : k, v === true ? '' : v);
  }
  e.append(...hijos.flat().filter(x => x != null && x !== false));
  return e;
}
function icono(nombre) {
  const svg = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), use = document.createElementNS('http://www.w3.org/2000/svg', 'use');
  svg.setAttribute('class', 'icono'); svg.setAttribute('aria-hidden', 'true'); use.setAttribute('href', 'iconos.svg#' + nombre); svg.append(use);
  return svg;
}
const nota = texto => h('p', { clase: 'nota' }, icono('alerta'), h('span', {}, texto));
const vacio = (...hijos) => h('div', { clase: 'vacio' }, icono('vacio'), ...hijos);
class ErrorApi extends Error { constructor(estado, mensaje) { super(mensaje); this.estado = estado; } }
async function pedir(ruta, metodo = 'GET') {
  const r = await fetch('/api' + ruta, { method: metodo, headers: { Authorization: 'Bearer ' + token } });
  const texto = await r.text();
  if (!r.ok) { let motivo; try { motivo = JSON.parse(texto).detail; } catch { } throw new ErrorApi(r.status, motivo ?? `ZeroDeployer ha respondido ${r.status}.`); }
  return r.headers.get('content-type')?.includes('json') ? JSON.parse(texto) : texto;
}
const corto = sha => sha.slice(0, 8);
const duracion = s => s < 60 ? `${Math.round(s)} s` : s < 3600 ? `${Math.floor(s / 60)} min ${Math.round(s % 60)} s` : `${Math.floor(s / 3600)} h ${Math.round(s % 3600 / 60)} min`;
const relativo = new Intl.RelativeTimeFormat('es', { numeric: 'auto' });
function hace(fecha) {
  const s = (new Date(fecha) - Date.now()) / 1000;
  if (s > -45) return 'ahora mismo';
  const [n, unidad] = s > -3600 ? [s / 60, 'minute'] : s > -86400 ? [s / 3600, 'hour'] : [s / 86400, 'day'];
  return relativo.format(Math.round(n), unidad);
}
const momento = fecha => h('time', { datetime: fecha, title: new Date(fecha).toLocaleString('es') }, hace(fecha));
const buscarApp = nombre => apps?.find(a => a.nombre === nombre);
const enCurso = app => lista?.find(d => d.aplicacion === app && !d.terminado && d.estado !== 'EnCola') ?? lista?.find(d => d.aplicacion === app && !d.terminado);

// ---------- Piezas ----------
const fallido = d => ['Fallido', 'Revertido'].includes(d.estado);
const estado = d => h('span', { clase: 'estado ' + (!d.terminado ? 'marcha' : fallido(d) ? 'mal' : '') }, fallido(d) ? icono('alerta') : null, ESTADOS[d.estado] ?? d.estado);
function salud(a) {
  if (a.error) return h('span', { clase: 'estado mal' }, icono('alerta'), 'Estado desconocido');
  if (!a.activo) return h('span', { clase: 'estado' }, 'Sin desplegar');
  return h('span', { clase: 'estado ' + (a.fallo ? 'mal' : '') }, a.fallo ? icono('alerta') : null, a.fallo ? 'No responde' : 'Responde');
}
const commit = (sha, app) => app?.enGitHub ? h('a', { clase: 'mono', href: `https://github.com/${app.repositorio}/commit/${sha}`, target: '_blank', rel: 'noopener', title: 'Ver en GitHub: ' + sha }, corto(sha)) : h('span', { clase: 'mono', title: sha }, corto(sha));
const colores = a => h('div', { clase: 'colores' }, a.colores.map(c => {
  const activo = c.color === a.activo;
  return h('div', { clase: `color ${c.color} ${c.sha ? 'ocupado' : ''} ${activo ? 'activo' : ''}` }, h('b', {}, c.color),
    c.sha ? h('span', { clase: 'mono', title: c.sha }, corto(c.sha)) : null,
    h('span', {}, [activo ? 'Recibe el tráfico' : c.sha ? 'Sin tráfico' : 'Libre', c.sha && !c.enMarcha ? 'parado' : null].filter(Boolean).join(', ')));
}));
const direcciones = a => a.direcciones.map(d => h('a', { href: d, target: '_blank', rel: 'noopener' }, new URL(d).host, ' ', icono('fuera')));

/** Los pasos que no usa la aplicación no se muestran, salvo que hayan ocurrido. `fases`: [estado, segundo del día] leídas del log. */
function pasos(d, app, fases = [], breves = false) {
  const vistos = new Map(fases), nombres = Object.keys(PASOS).filter(p => vistos.has(p) || d.estado === p ||
    (p === 'EsperandoTests' ? app?.esperarTests && d.origen === 'Webhook' : p === 'Migrando' ? app?.conMigracion : true));
  const ultimo = d.estado === 'Revirtiendo' ? 'Drenando' : PASOS[d.estado] ? d.estado : fases.findLast(([f]) => PASOS[f])?.[0] ?? 'EnCola', hasta = nombres.indexOf(ultimo);
  return h('ol', { clase: 'pasos' + (breves ? ' breves' : ''), 'aria-label': 'Pasos del despliegue' }, nombres.map((p, i) => {
    const clase = i < hasta || d.estado === 'Completado' ? 'hecho' : i > hasta ? '' : d.terminado ? 'mal' : 'ahora';
    const n = fases.findIndex(([f]) => f === p), siguiente = fases[n + 1], tardo = n >= 0 && siguiente ? (siguiente[1] - fases[n][1] + 86400) % 86400 : null;
    return h('li', { clase: d.estado === 'Cancelado' && clase === 'mal' ? '' : clase, 'aria-current': clase === 'ahora' ? 'step' : null }, h('span', {}, PASOS[p]), tardo == null ? null : h('span', { clase: 'suave' }, duracion(tardo)));
  }));
}

function historial(despliegues, conApp) {
  if (!despliegues.length) return vacio(h('p', {}, 'Todavía no hay despliegues.'), buscarApp(pagina.id) ? h('button', { onclick: () => dialogoDesplegar(buscarApp(pagina.id)) }, 'Desplegar el último commit') : null);
  return h('ol', { clase: 'historial' }, despliegues.map(d => {
    const app = buscarApp(d.aplicacion), activa = app?.colores.find(c => c.color === app.activo)?.sha;
    const boton = conApp || !app || !d.terminado || d.sha === activa ? null
      : d.estado === 'Completado' ? 'Volver a esta versión' : d.estado === 'Fallido' ? 'Reintentar' : null;
    return h('li', {}, h('span', {}, estado(d)), commit(d.sha, app),
      h('span', {}, conApp ? [h('a', { href: '#/app/' + d.aplicacion }, d.aplicacion), ' '] : null,
        h('span', { clase: 'suave' }, d.origen === 'Manual' ? 'A mano, ' : 'Push, ', momento(d.creado), d.terminado && d.estado !== 'Cancelado' ? `, tardó ${duracion((new Date(d.terminado) - new Date(d.creado)) / 1000)}` : '')),
      h('span', { clase: 'fin' }, boton ? h('button', { clase: 'enlace', 'data-foco': 'b' + d.id, onclick: () => dialogoDesplegar(app, d.sha, boton) }, boton) : null,
        h('a', { href: '#/despliegue/' + d.id, 'data-foco': 'd' + d.id, 'aria-label': `Detalle del despliegue ${corto(d.sha)}` }, 'Detalle')),
      d.motivo ? h('span', { clase: 'motivo' }, d.motivo) : null);
  }));
}

// ---------- Desplegar ----------
function dialogoDesplegar(app, sha, titulo) {
  const error = h('p', { clase: 'error', role: 'alert' }), aceptar = h('button', { clase: 'principal' }, titulo ?? 'Desplegar');
  const campo = h('input', { id: 'sha', name: 'sha', 'aria-label': 'SHA completo del commit', placeholder: 'SHA completo del commit', autocomplete: 'off', spellcheck: 'false', disabled: true });
  const opcion = (valor, texto) => h('label', { clase: 'linea' }, h('input', { type: 'radio', name: 'que', value: valor, checked: valor === 'rama', onchange: () => { campo.disabled = valor === 'rama'; if (valor === 'sha') campo.focus(); } }), texto);
  const cuadro = h('dialog', { 'aria-labelledby': 'titulo-dialogo', onclose: () => cuadro.remove() }, h('form', { method: 'dialog', onsubmit: async e => {
    e.preventDefault();
    const elegido = sha ?? (campo.disabled ? null : campo.value.trim().toLowerCase());
    if (elegido != null && !/^([0-9a-f]{40}|[0-9a-f]{64})$/.test(elegido)) { error.textContent = 'Escribe el SHA completo: 40 caracteres, o 64 si el repositorio usa SHA-256.'; return; }
    aceptar.disabled = true; error.textContent = '';
    try {
      const d = await pedir(`/aplicaciones/${app.nombre}/desplegar${elegido ? '?sha=' + elegido : ''}`, 'POST');
      cuadro.close(); location.hash = '#/despliegue/' + d.id;
    } catch (ex) {
      if (ex.estado === 401) { cuadro.close(); return salir('El token ya no es válido.'); }
      error.textContent = ex instanceof ErrorApi ? ex.message : 'No se ha podido conectar. Mira el historial antes de repetirlo: puede haberse encolado.'; aceptar.disabled = false;
    }
  } },
    h('h2', { id: 'titulo-dialogo' }, sha ? `${titulo}: ${app.nombre}` : `Desplegar ${app.nombre}`),
    sha ? h('p', {}, 'Se desplegará el commit ', h('span', { clase: 'mono' }, corto(sha)), '. Si su imagen ya no se conserva, se reconstruye.')
      : h('div', {}, opcion('rama', `Último commit de ${app.rama}`), opcion('sha', 'Un commit concreto'), campo),
    app.esperarTests ? h('p', { clase: 'suave' }, 'Los despliegues a mano no esperan a los tests.') : null,
    sha && titulo !== 'Reintentar' ? h('p', { clase: 'suave' }, 'Volver atrás no deshace los cambios de la base de datos.') : null,
    enCurso(app.nombre) ? h('p', { clase: 'nota neutra' }, 'Hay un despliegue en marcha. Este esperará su turno y sustituirá al que ya estuviera en cola.') : null,
    error, h('div', { clase: 'fin' }, h('button', { type: 'button', onclick: () => cuadro.close() }, 'Cancelar'), aceptar)));
  document.body.append(cuadro); cuadro.showModal();
  if (sha) aceptar.focus();
}
const botonDesplegar = a => h('button', { clase: 'principal', 'data-foco': 'desplegar-' + a.nombre, onclick: () => dialogoDesplegar(a) }, 'Desplegar');

// ---------- Páginas ----------
function tarjeta(a) {
  const d = enCurso(a.nombre), ultimo = a.ultimo;
  return h('article', { clase: 'panel bloque' },
    h('div', { clase: 'fila' }, h('h2', { clase: 'crece' }, h('a', { href: '#/app/' + a.nombre, 'data-foco': 'app-' + a.nombre }, a.nombre)), salud(a)),
    h('p', { clase: 'fila suave' }, direcciones(a)),
    a.error || a.fallo ? nota(a.error ?? `${a.rutaSalud}: ${a.fallo}`) : null,
    a.colores.length ? colores(a) : null,
    d ? h('div', { clase: 'bloque' }, pasos(d, a, [], true)) : null,
    h('div', { clase: 'fila' }, h('span', { clase: 'crece fila' }, d ?? ultimo ? [estado(d ?? ultimo), h('a', { href: '#/despliegue/' + (d ?? ultimo).id }, corto((d ?? ultimo).sha)), h('span', { clase: 'suave' }, momento((d ?? ultimo).creado))] : h('span', { clase: 'suave' }, 'Todavía no hay despliegues.')), botonDesplegar(a)));
}
function resumen() {
  const caidas = apps.filter(a => a.fallo).length, dudas = apps.filter(a => a.error).length, marcha = apps.filter(a => enCurso(a.nombre)).length;
  const n = (x, uno, varios) => x === 1 ? `1 aplicación ${uno}` : `${x} aplicaciones ${varios}`;
  return caidas ? n(caidas, 'no responde', 'no responden') : dudas ? n(dudas, 'sin datos', 'sin datos') : marcha ? n(marcha, 'desplegándose', 'desplegándose')
    : apps.some(a => a.activo) ? 'Todo responde' : 'Nada desplegado todavía';
}
const inicio = () => [h('h1', { clase: 'titular' }, resumen()), h('section', { clase: 'apps', 'aria-label': 'Aplicaciones' }, apps.map(tarjeta)),
  h('section', { clase: 'panel bloque' }, h('h2', {}, 'Últimos despliegues'), historial(lista.slice(0, 15), true))];

function paginaApp() {
  const a = buscarApp(pagina.id);
  if (!a) return [vacio(h('p', {}, 'Esa aplicación no existe.'), h('a', { href: '#/' }, 'Ver todas'))];
  const d = enCurso(a.nombre), dato = (nombre, ...valor) => h('div', {}, h('dt', {}, nombre), h('dd', {}, ...valor));
  return [h('div', { clase: 'fila' }, h('div', { clase: 'crece' }, h('a', { href: '#/', clase: 'volver' }, icono('volver'), 'Aplicaciones'), h('h1', {}, a.nombre)), salud(a), botonDesplegar(a)),
    a.error || a.fallo ? nota(a.error ?? `${a.rutaSalud}: ${a.fallo}`) : null,
    a.colores.length ? h('div', { clase: 'grande' }, colores(a)) : null,
    d ? h('section', { clase: 'panel bloque' }, h('div', { clase: 'fila' }, h('h2', { clase: 'crece' }, 'Desplegando ', h('span', { clase: 'mono' }, corto(d.sha))), h('a', { href: '#/despliegue/' + d.id }, 'Ver el log en directo')), pasos(d, a)) : null,
    h('section', { clase: 'panel bloque' }, h('h2', {}, 'Historial'), historial(lista, false)),
    h('section', { clase: 'panel bloque' }, h('h2', {}, 'Ajustes'), h('dl', { clase: 'datos' },
      dato('Direcciones', h('span', { clase: 'fila' }, direcciones(a))), dato('Repositorio', a.enGitHub ? h('a', { href: 'https://github.com/' + a.repositorio, target: '_blank', rel: 'noopener' }, a.repositorio) : a.repositorio), dato('Rama', a.rama),
      dato('Ruta de salud', a.rutaSalud), dato('Drenaje', `${a.drenajeSegundos} s`), dato('Límites', `${a.memoriaMb} MB, ${a.cpus} CPU`), dato('Espera a los tests', a.esperarTests ? 'Sí' : 'No'), dato('Migraciones', a.conMigracion ? 'Sí' : 'No')),
      h('p', { clase: 'suave' }, 'Se cambian en aplicaciones.json, en el servidor.'))];
}

function cabeceraDespliegue() {
  const d = detalle.d, a = buscarApp(d.aplicacion);
  return [h('div', { clase: 'fila' }, h('div', { clase: 'crece' }, h('a', { href: '#/app/' + d.aplicacion, clase: 'volver', 'data-foco': 'volver' }, icono('volver'), d.aplicacion), h('h1', {}, 'Despliegue de ', commit(d.sha, a))), estado(d)),
    h('p', { clase: 'suave' }, d.origen === 'Manual' ? 'Pedido a mano ' : 'Por un push, ', momento(d.creado), d.color ? `, en ${d.color}` : '', d.terminado ? `, tardó ${duracion((new Date(d.terminado) - new Date(d.creado)) / 1000)}` : ''),
    d.motivo ? fallido(d) ? nota(d.motivo) : h('p', { clase: 'nota neutra' }, d.motivo) : null,
    h('section', { clase: 'panel' }, pasos(d, a, detalle.fases))];
}
function montarDespliegue() {
  const log = h('pre', { clase: 'log', tabindex: '0', 'aria-label': 'Log del despliegue' }), rotulo = h('span', {}, 'Copiar'), copiar = h('button', { onclick: async () => {
    try { await navigator.clipboard.writeText(log.textContent); rotulo.textContent = 'Copiado'; } catch { rotulo.textContent = 'No se ha podido copiar'; }
    setTimeout(() => rotulo.textContent = 'Copiar', 2000);
  } }, icono('copiar'), rotulo);
  const bajar = h('button', { onclick: () => { const url = URL.createObjectURL(new Blob([log.textContent], { type: 'text/plain' })); h('a', { href: url, download: detalle.d.id + '.log' }).click(); setTimeout(() => URL.revokeObjectURL(url), 1000); } }, icono('descargar'), 'Descargar');
  Object.assign(detalle, { log, arriba: h('div', { clase: 'bloque' }) });
  vista.replaceChildren(detalle.arriba, h('section', { clase: 'bloque' }, h('div', { clase: 'fila' }, h('h2', { clase: 'crece' }, 'Log'), h('span', { clase: 'suave' }, 'Horas en UTC'), copiar, bajar), log));
}
function anadirLog(texto) {
  if (!texto) return;
  const { log } = detalle, abajo = log.scrollHeight - log.scrollTop - log.clientHeight < 40, trozos = []; let normal = '';
  detalle.leido += texto.length;
  for (const linea of texto.split(/(?<=\n)/)) {
    const [, hora, min, s, fase] = /^(\d\d):(\d\d):(\d\d) == (\w+)/.exec(linea) ?? [];
    if (!ESTADOS[fase]) { normal += linea; continue; }
    detalle.fases.push([fase, hora * 3600 + min * 60 + +s]);
    trozos.push(normal, h('b', { clase: ['Fallido', 'Revertido'].includes(fase) ? 'mal' : null }, linea)); normal = '';
  }
  log.append(...trozos, normal);
  if (abajo) log.scrollTop = log.scrollHeight; // Si has subido a leer algo, no te mueve.
}

/** Solo toca la página si algo ha cambiado, y devuelve el foco a donde estaba. */
function pintar() {
  if (!token || (pagina.tipo === 'despliegue' ? !detalle?.d : !apps || !lista)) return;
  const huella = JSON.stringify([pagina, apps, pagina.tipo === 'despliegue' ? [detalle.d, detalle.fases] : lista]);
  if (huella === pintado) return;
  pintado = huella;
  if (recienLlegado) { recienLlegado = false; vista.classList.add('entra'); setTimeout(() => vista.classList.remove('entra'), 700); }
  const foco = document.activeElement?.dataset?.foco;
  if (pagina.tipo === 'despliegue') detalle.arriba.replaceChildren(...cabeceraDespliegue().filter(Boolean));
  else vista.replaceChildren(...(pagina.tipo === 'app' ? paginaApp() : inicio()).filter(Boolean));
  if (foco) document.querySelector(`[data-foco="${CSS.escape(foco)}"]`)?.focus({ preventScroll: true });
  const d = detalle?.d;
  document.title = (d ? `${ESTADOS[d.estado]}: ${d.aplicacion} ${corto(d.sha)}` : pagina.tipo === 'app' ? pagina.id : resumen()) + ' · ZeroDeployer';
}

// ---------- Datos ----------
function fallo(ex) {
  if (ex.estado === 401) return salir('El token no es válido.');
  $('#conexion').textContent = ex instanceof ErrorApi ? ex.message : 'Sin conexión con ZeroDeployer. Reintentando…';
}
// Aparte: con una aplicación caída tarda unos segundos en contestar, y no debe frenar lo demás.
async function leerApps() {
  if (pidiendoApps) return;
  pidiendoApps = true; const con = token;
  try { const nuevas = await pedir('/aplicaciones'); if (con === token) { apps = nuevas; pintar(); } }
  catch (ex) { if (con === token) fallo(ex); }
  finally { pidiendoApps = false; appsLeidas = Date.now(); }
}
async function ciclo() {
  clearTimeout(reloj);
  if (!token || document.hidden) return;
  const mio = ++turno; let marcha = false;
  try {
    let vistos;
    if (pagina.tipo === 'despliegue') {
      const d = await pedir('/despliegues/' + encodeURIComponent(pagina.id));
      if (mio !== turno) return;
      const texto = await pedir(`/despliegues/${d.id}/log?desde=${detalle.leido}`);
      if (mio !== turno) return;
      if (!detalle.log) montarDespliegue();
      detalle.d = d; anadirLog(texto); vistos = [d];
    } else {
      const nueva = await pedir('/despliegues' + (pagina.tipo === 'app' ? '?aplicacion=' + encodeURIComponent(pagina.id) : ''));
      if (mio !== turno) return;
      vistos = lista = nueva;
    }
    $('#conexion').textContent = '';
    marcha = vistos.some(d => !d.terminado);
    const ahora = vistos.map(d => d.id + d.estado).join();
    if (ahora !== firma || Date.now() - appsLeidas > 10000) { firma = ahora; leerApps(); }
    pintar();
  } catch (ex) {
    if (mio !== turno) return;
    if (ex.estado === 404) { vista.replaceChildren(vacio(h('p', {}, 'Ese despliegue no existe o ya no se conserva.'), h('a', { href: '#/' }, 'Ver las aplicaciones'))); return; }
    fallo(ex);
    if (!token) return;
  }
  reloj = setTimeout(ciclo, marcha ? 1500 : 5000);
}

// ---------- Navegación y acceso ----------
function navegar() {
  const [, tipo, id] = location.hash.split('/');
  try { pagina = ['app', 'despliegue'].includes(tipo) && id ? { tipo, id: decodeURIComponent(id) } : { tipo: 'inicio' }; } catch { pagina = { tipo: 'inicio' }; }
  lista = null; pintado = firma = ''; detalle = pagina.tipo === 'despliegue' ? { leido: 0, fases: [] } : null;
  document.querySelector('dialog')?.close();
  if (!token) return acceso();
  $('.cabecera').hidden = false; document.body.classList.remove('entrada');
  vista.replaceChildren(...['bajo', 'alto', 'alto'].map(t => h('div', { clase: 'hueco ' + t, 'aria-hidden': 'true' })), h('p', { clase: 'suave', role: 'status' }, 'Cargando…'));
  recienLlegado = true; scrollTo(0, 0); ciclo();
}
function salir(motivo = '') {
  sessionStorage.removeItem('token'); token = apps = null; turno++; clearTimeout(reloj);
  document.querySelector('dialog')?.close(); acceso(motivo);
}
function acceso(motivo = '') {
  $('.cabecera').hidden = true; document.body.classList.add('entrada'); document.title = 'Entrar · ZeroDeployer';
  const error = h('p', { clase: 'error', role: 'alert' }, motivo), boton = h('button', { clase: 'principal' }, 'Entrar');
  const campo = h('input', { id: 'token', type: 'password', required: true, autocomplete: 'current-password' });
  vista.replaceChildren(h('div', {}, h('h1', {}, 'ZeroDeployer'), h('p', { clase: 'lema' }, 'Despliega con cada push, sin cortar el servicio.')), h('form', { onsubmit: async e => {
    e.preventDefault(); boton.disabled = true; error.textContent = ''; token = campo.value.trim();
    try { await pedir('/despliegues'); sessionStorage.setItem('token', token); navegar(); }
    catch (ex) { token = null; boton.disabled = false; error.textContent = ex.estado === 401 ? 'El token no es válido.' : ex instanceof ErrorApi ? ex.message : 'No se ha podido conectar.'; campo.select(); }
  } }, h('label', { for: 'token' }, 'Token de la API', campo), error, h('p', {}, 'Es el TOKEN_API de tu .env. Se olvida al cerrar la pestaña.'), boton));
  campo.focus();
}
$('#salir').addEventListener('click', () => salir());
addEventListener('hashchange', navegar);
document.addEventListener('visibilitychange', () => { if (!document.hidden) ciclo(); });
setInterval(() => { for (const t of document.querySelectorAll('time')) t.textContent = hace(t.dateTime); }, 30000);
navegar();

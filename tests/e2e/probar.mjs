// Prueba de extremo a extremo con Docker real: node tests/e2e/probar.mjs [grupo]
// Sin grupo los lanza todos a la vez: cada uno tiene su deployer, su proxy, su red y sus puertos, y borra al terminar todo lo que crea.
import { execFileSync, spawn } from 'node:child_process';
import { createHmac, randomBytes } from 'node:crypto';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const GRUPOS = { trafico, reinicios, reversion, github, migraciones }, IMAGEN = 'zd-e2e-deployer', raiz = join(import.meta.dirname, '../..'), grupo = process.argv[2];
if (!grupo) {
  const correr = (...args) => new Promise(r => {
    let texto = ''; const p = spawn(args[0], args.slice(1), { cwd: raiz });
    p.stdout.on('data', t => texto += t); p.stderr.on('data', t => texto += t); p.on('error', e => r({ codigo: 1, texto: e.message })); p.on('close', codigo => r({ codigo, texto }));
  });
  const imagen = await correr('docker', 'build', '-q', '-t', IMAGEN, '.');
  if (imagen.codigo) { console.error(imagen.texto); process.exit(1); }
  const resultados = await Promise.all(Object.keys(GRUPOS).map(async nombre => {
    const r = await correr(process.execPath, import.meta.filename, nombre, '--sin-build');
    console.log(`\n######## ${nombre}: ${r.codigo ? 'FALLA' : 'correcto'}\n${r.texto.trim()}`);
    return r.codigo;
  }));
  await correr('docker', 'rmi', IMAGEN);
  process.exit(resultados.some(Boolean) ? 1 : 0);
}
if (!GRUPOS[grupo]) { console.error('Grupos: ' + Object.keys(GRUPOS).join(', ')); process.exit(1); }

const n = Object.keys(GRUPOS).indexOf(grupo) * 10, PROYECTO = 'zd-e2e-' + grupo, dir = mkdtempSync(join(tmpdir(), 'zd-e2e-'));
const APP = PROYECTO + '-demo', PROXY = 8180 + n, BLUE = PROXY + 1, GREEN = PROXY + 2, HTTPS = PROXY + 3, API = 9180 + n, AVISOS = API + 1, secreto = randomBytes(32).toString('hex'), token = randomBytes(32).toString('hex');
const ejecutar = (programa, args, opciones = {}) => execFileSync(programa, args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], ...opciones }).trim();
const docker = (...args) => ejecutar('docker', args);
const git = (...args) => ejecutar('git', ['-C', join(dir, 'codigo'), '-c', 'user.name=e2e', '-c', 'user.email=e2e@example.com', '-c', 'core.autocrlf=false', ...args]);
const espera = ms => new Promise(r => setTimeout(r, ms));
const comprobar = (condicion, que) => { if (!condicion) throw new Error('FALLA: ' + que); console.log('  ok  ' + que); };
async function hasta(que, prueba, segundos = 90) {
  for (const fin = Date.now() + segundos * 1000; Date.now() < fin; await espera(250)) { const r = await prueba().catch(() => null); if (r) return r; }
  throw new Error('No llega: ' + que);
}

// ---------- Aplicación de prueba ----------
mkdirSync(join(dir, 'repos')); mkdirSync(join(dir, 'codigo'));
writeFileSync(join(dir, 'gitconfig'), '[safe]\n\tdirectory = *\n');
writeFileSync(join(dir, 'codigo/Dockerfile'), 'FROM node:22-alpine\nWORKDIR /app\nCOPY . .\nCMD ["node","app.js"]\n');
writeFileSync(join(dir, 'codigo/app.js'), `
const http = require('http'), { version, sana, enferma, terca } = require('./version.json'), inicio = Date.now();
let mala = false;
console.log('arranca', version);
const servidor = http.createServer((p, r) => {
  if (p.url === '/health') { r.statusCode = sana && !mala && Date.now() - inicio > 1500 ? 200 : 503; return r.end(); }
  if (p.url === '/mala' || enferma) mala = true; // Enferma con la primera visita.
  if (p.url === '/buena') mala = false;
  setTimeout(() => r.end(version + ' ' + process.env.SALUDO + (process.env.Correo__Clave ? ' ' + process.env.Correo__Clave : '')), p.url === '/lenta' ? 3000 : 5);
}).listen(3000);
process.on('SIGTERM', () => terca || servidor.close(() => process.exit(0)));
`);
writeFileSync(join(dir, 'codigo/migrar.js'), `
const { version, migracion } = require('./version.json');
console.log('migra ' + version + (process.env.Correo__Clave ? ' con clave' : ' sin clave'));
setTimeout(() => { console.log('fin de ' + version); process.exit(migracion === 'mal' ? 3 : 0); }, migracion === 'lenta' ? 6000 : 100);
`);
git('init', '-q', '-b', 'main');
ejecutar('git', ['init', '-q', '--bare', '-b', 'main', join(dir, 'repos/demo.git')]);
function subir(version, sana = true, extra = {}) {
  writeFileSync(join(dir, 'codigo/version.json'), JSON.stringify({ version, sana, ...extra }));
  git('add', '-A'); git('commit', '-q', '-m', version); git('push', '-q', join(dir, 'repos/demo.git'), 'main');
  return git('rev-parse', 'HEAD');
}

// ---------- Configuración del deployer ----------
writeFileSync(join(dir, 'aplicaciones.json'), JSON.stringify({ Aplicaciones: [{
  Nombre: APP, Repositorio: 'ofm/demo', Url: 'file:///repos/demo.git', Dominios: ['demo.localhost'], PuertoInterno: 3000, PuertoBlue: BLUE, PuertoGreen: GREEN,
  SaludIntervaloSegundos: 1, SaludTimeoutSegundos: 6, DrenajeSegundos: 4, ParadaSegundos: 5, ...(grupo === 'github' && { TokenGit: 'de-mentira', EsperarTests: true, PublicarEstado: true, TestsIntervaloSegundos: 1, TestsTimeoutMinutos: 1 }),
  ...(grupo === 'migraciones' && { ComandoMigracion: ['node', 'migrar.js'], AppConfigUrl: `http://host.docker.internal:${AVISOS}`, AppConfigKey: '${CLAVE_E2E}' }), MemoriaMb: 200, Cpus: 0.5, Variables: { SALUDO: 'hola "mundo" $HOME' }
}] }));
writeFileSync(join(dir, 'extra.json'), JSON.stringify({ services: { deployer: {
  image: IMAGEN, // Nombre propio: el de siempre es el de una instalación de verdad en este mismo equipo.
  extra_hosts: ['host.docker.internal:host-gateway'],
  environment: { CLAVE_E2E: 'key-de-prueba', ZeroDeployer__ApiGitHub: `http://host.docker.internal:${AVISOS}/`, ZeroDeployer__VigilanciaSegundos: grupo === 'reversion' ? '1' : '30' },
  volumes: [`${join(dir, 'aplicaciones.json')}:/config/aplicaciones.json:ro`, `${join(dir, 'repos')}:/repos:ro`, `${join(dir, 'gitconfig')}:/root/.gitconfig:ro`]
} } }));
const compose = (...args) => ejecutar('docker', ['compose', '-p', PROYECTO, '-f', join(raiz, 'docker-compose.yml'), '-f', join(dir, 'extra.json'), ...args], { env: { ...process.env,
  SECRETO_WEBHOOK: secreto, TOKEN_API: token, HTTPS: 'false', DOMINIO_WEBHOOK: 'deploy.localhost', RED: PROYECTO, PUERTO_HTTP: String(PROXY), PUERTO_HTTPS: String(HTTPS), PUERTO_API: String(API),
  AVISOS_WEBHOOK: `http://host.docker.internal:${AVISOS}/`, CACHE_BUILD_GB: '0', // La caché es de todo el equipo: una prueba no debe borrarla.
  TELEGRAM_TOKEN: '', TELEGRAM_CHAT: '' } });

// ---------- Clientes ----------
function pedir(ruta, { puerto = PROXY, host = 'demo.localhost', metodo = 'GET', cabeceras = {}, cuerpo } = {}) {
  return new Promise((bien, mal) => {
    const p = http.request({ host: '127.0.0.1', port: puerto, path: ruta, method: metodo, agent: ruta === '/lenta' ? undefined : false, // Unas reutilizan la conexión y otras abren una nueva: se cortan por motivos distintos.
      headers: { Host: host, ...cabeceras }, timeout: 15000 }, r => {
      let texto = ''; r.on('data', t => texto += t); r.on('end', () => bien({ estado: r.statusCode, texto })); r.on('error', mal);
    });
    p.on('error', mal); p.on('timeout', () => p.destroy(new Error('timeout'))); p.end(cuerpo);
  });
}
// Entra por el proxy, como lo haría GitHub.
function webhook(sha, firma) {
  const cuerpo = JSON.stringify({ ref: 'refs/heads/main', after: sha, repository: { full_name: 'OFM/demo' } });
  firma ??= 'sha256=' + createHmac('sha256', secreto).update(cuerpo).digest('hex');
  return pedir('/webhooks/github', { host: 'deploy.localhost', metodo: 'POST', cuerpo, cabeceras: { 'X-Hub-Signature-256': firma, 'X-GitHub-Event': 'push', 'Content-Type': 'application/json' } });
}
async function api(ruta, metodo = 'GET') {
  const r = await pedir('/api' + ruta, { puerto: API, metodo, cabeceras: { Authorization: 'Bearer ' + token } });
  if (r.estado >= 300) throw new Error(`${ruta}: ${r.estado} ${r.texto}`);
  return r.texto.startsWith('{') || r.texto.startsWith('[') ? JSON.parse(r.texto) : r.texto;
}
const despliegue = async sha => (await api('/despliegues')).find(d => d.sha === sha);
const terminado = sha => hasta('fin de ' + sha.slice(0, 8), async () => { const d = await despliegue(sha); return d?.terminado && d; });
const contenedores = () => docker('ps', '-a', '--filter', `label=zerodeployer.app=${APP}`, '--format', '{{.Names}}').split('\n').filter(Boolean).sort();

// Recibe los avisos y hace de API de GitHub.
const avisos = [], tests = {}, estados = []; let githubCaido = false, appConfigCaido = false;
const receptor = http.createServer((p, r) => { let t = ''; p.on('data', d => t += d); p.on('end', () => {
  const url = new URL(p.url, 'http://x');
  if (url.pathname === '/api/v1/config') { r.statusCode = appConfigCaido ? 503 : p.headers['x-api-key'] === 'key-de-prueba' ? 200 : 401; return r.end(JSON.stringify({ valores: { 'Correo:Clave': 'se$creta' }, flags: {} })); }
  if (!url.pathname.startsWith('/repos/')) { avisos.push(JSON.parse(t)); return r.end(); }
  if (githubCaido || p.headers.authorization !== 'Bearer de-mentira') { r.statusCode = 502; return r.end(); }
  if (p.method === 'POST') { estados.push([url.pathname.split('/').pop(), JSON.parse(t).state].join(' ')); r.statusCode = 201; return r.end('{}'); }
  const conclusion = tests[url.searchParams.get('head_sha')];
  r.end(JSON.stringify({ workflow_runs: conclusion === undefined ? [] : [{ name: 'CI', status: conclusion ? 'completed' : 'in_progress', conclusion }] }));
}); }).listen(AVISOS);
let carga = false; const fallos = []; let peticiones = 0;
async function cargar(ruta) {
  while (carga) {
    try { const r = await pedir(ruta); peticiones++; if (r.estado !== 200) fallos.push(`${ruta} ${r.estado}`); } catch (e) { fallos.push(`${ruta} ${e.message}`); }
    await espera(10);
  }
}

let clientes = [];
function empezarCarga() { carga = true; clientes = ['/', '/', '/', '/', '/lenta', '/lenta', '/lenta'].map(cargar); }
async function terminarCarga() {
  carga = false; await Promise.all(clientes);
  comprobar(peticiones > 0 && fallos.length === 0, `${peticiones} peticiones durante los despliegues, ${fallos.length} fallidas ${fallos.slice(0, 5).join(' | ')}`);
}

// ---------- Grupos ----------
// Recargar Caddy corta conexiones nuevas, pero tan pocas que el tráfico de prueba no siempre lo detecta.
const recargas = () => ejecutar('docker', ['exec', `${PROYECTO}-proxy-1`, 'stat', '-c', '%Y %s', '/config/caddy/autosave.json']);

async function trafico() {
  console.log('Seguridad');
  comprobar((await webhook('a'.repeat(40), 'sha256=' + '0'.repeat(64))).estado === 401, 'rechaza una firma falsa');
  comprobar((await pedir('/api/despliegues', { puerto: API })).estado === 401, 'la API exige su token');
  comprobar((await pedir('/api/despliegues', { host: 'deploy.localhost', cabeceras: { Authorization: 'Bearer ' + token } })).texto === '', 'el proxy no publica la API');

  const panel = await pedir('/', { puerto: API });
  const guion = /src="(\/assets\/[^"]+\.js)"/.exec(panel.texto)?.[1];
  comprobar(panel.estado === 200 && guion && (await pedir(guion, { puerto: API })).estado === 200, 'sirve el panel');
  comprobar((await pedir('/', { host: 'deploy.localhost' })).texto === '', 'el proxy no publica el panel');

  console.log('Primer despliegue');
  const v1 = subir('v1');
  comprobar((await webhook(v1)).estado === 202, 'acepta el push');
  comprobar((await terminado(v1)).estado === 'Completado', 'v1 completado');
  comprobar(docker('inspect', `zd-${APP}-blue`, '--format', '{{.HostConfig.Memory}} {{.HostConfig.MemorySwap}} {{.HostConfig.NanoCpus}}') === '209715200 209715200 500000000', 'con sus límites de memoria y CPU');
  comprobar(docker('inspect', `zd-${APP}-blue`, '--format', '{{.HostConfig.CapDrop}} {{.HostConfig.SecurityOpt}} {{.HostConfig.PidsLimit}}') === '[ALL] [no-new-privileges] 512', 'sin permisos de más');
  comprobar((await pedir('/')).texto === 'v1 hola "mundo" $HOME', 'responde v1 con sus variables de entorno');

  console.log('Blue-green con tráfico');
  empezarCarga(); const recarga = recargas();
  const v2 = subir('v2'); await webhook(v2);
  await hasta('verificación', async () => (await despliegue(v2)).estado === 'Verificando');
  comprobar((await pedir('/')).texto.startsWith('v1'), 'mientras se verifica Green, responde v1');
  // El contenedor acaba de arrancar: puede tardar un momento en escuchar.
  await hasta('Green en su puerto', async () => (await pedir('/', { puerto: GREEN })).texto.startsWith('v2')); comprobar(true, 'Green ya se puede mirar en su puerto');
  comprobar((await terminado(v2)).color === 'Green', 'v2 completado en Green');
  comprobar((await pedir('/')).texto.startsWith('v2'), 'responde v2');
  comprobar(contenedores().join() === `zd-${APP}-green`, 'Blue eliminado');
  const [estado] = await api('/aplicaciones');
  comprobar(estado.activo === 'Green' && !estado.fallo && !estado.error && estado.colores.map(c => c.sha).join() === ',' + v2, 'el panel sabe que v2 atiende en Green');
  comprobar(!JSON.stringify(estado).includes('mundo'), 'y no recibe las variables de la aplicación');
  const { id } = await despliegue(v2), entero = await api(`/despliegues/${id}/log`);
  comprobar(await api(`/despliegues/${id}/log?desde=${entero.length - 10}`) === entero.slice(-10), 'el log se puede pedir a partir de un punto');

  console.log('Varios push seguidos');
  const v3 = subir('v3'); await webhook(v3);
  await hasta('v3 en marcha', async () => ['Construyendo', 'Arrancando', 'Verificando'].includes((await despliegue(v3)).estado));
  const v4 = subir('v4'); await webhook(v4); const v5 = subir('v5'); await webhook(v5);
  comprobar((await terminado(v5)).estado === 'Completado' && (await despliegue(v3)).estado === 'Completado', 'v3 y v5 completados, uno detrás de otro');
  comprobar((await despliegue(v4)).estado === 'Cancelado', 'v4 sustituido por v5');

  console.log('Versión rota');
  const v6 = subir('v6', false); await webhook(v6);
  comprobar((await terminado(v6)).estado === 'Fallido', 'v6 fallido');
  comprobar((await pedir('/')).texto.startsWith('v5') && contenedores().length === 1, 'sigue v5 y no quedan restos de v6');
  comprobar((await api(`/despliegues/${(await despliegue(v6)).id}/log`)).includes('arranca v6'), 'los logs de v6 están guardados');
  await hasta('aviso de v6', async () => avisos.some(a => a.sha === v6));
  comprobar(avisos.map(a => a.estado).join() === 'Completado,Completado,Completado,Completado,Fallido', 'un aviso por despliegue terminado, y v6 como fallido');

  console.log('Volver atrás');
  await webhook(v2); comprobar((await hasta('webhook repetido', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v2 && d.terminado && d; })).estado === 'Cancelado', 'un webhook antiguo repetido no despliega nada');
  await api(`/aplicaciones/${APP}/desplegar?sha=${v2}`, 'POST');
  await hasta('v2 de nuevo', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v2 && d.estado === 'Completado'; });
  comprobar((await pedir('/')).texto.startsWith('v2'), 'a mano sí: responde v2 otra vez');
  comprobar(recargas() === recarga, 'ningún cambio de tráfico ha recargado el proxy');
}

async function reinicios() {
  const v1 = subir('v1'); await webhook(v1); comprobar((await terminado(v1)).estado === 'Completado', 'v1 completado');
  empezarCarga();

  console.log('Deployer caído a mitad');
  const v2 = subir('v2'); await webhook(v2);
  await hasta('v2 verificándose', async () => (await despliegue(v2)).estado === 'Verificando');
  docker('kill', `${PROYECTO}-deployer-1`); await espera(1000);
  comprobar((await pedir('/')).texto.startsWith('v1'), 'sin deployer, la aplicación sigue respondiendo');
  docker('start', `${PROYECTO}-deployer-1`);
  await hasta('v2 recuperado', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v2 && d.estado === 'Completado'; });
  comprobar((await pedir('/')).texto.startsWith('v2') && contenedores().length === 1, 'al volver repite el despliegue y no deja restos');
  await terminarCarga(); // Reiniciar el proxy sí corta: es quien atiende.

  console.log('Proxy reiniciado');
  docker('restart', '-t', '2', `${PROYECTO}-proxy-1`);
  await hasta('proxy de vuelta', async () => (await pedir('/')).texto.startsWith('v2'), 15); comprobar(true, 'conserva las rutas');
  const v3 = subir('v3'); await webhook(v3); comprobar((await terminado(v3)).estado === 'Completado', 'y sigue aceptando despliegues');
}

async function reversion() {
  const v1 = subir('v1'); await webhook(v1); comprobar((await terminado(v1)).estado === 'Completado', 'v1 completado');
  empezarCarga();

  console.log('Versión que enferma con tráfico');
  const v2 = subir('v2', true, { enferma: true }); await webhook(v2);
  comprobar((await terminado(v2)).estado === 'Revertido', 'v2 revertido');
  comprobar((await pedir('/')).texto.startsWith('v1') && contenedores().join() === `zd-${APP}-blue`, 'vuelve a responder v1 y no quedan restos de v2');
  await hasta('aviso', async () => avisos.some(a => a.sha === v2 && a.estado === 'Revertido')); comprobar(true, 'avisa de la vuelta atrás');

  console.log('Deployer caído a mitad de la vuelta atrás');
  const v3 = subir('v3', true, { enferma: true, terca: true }); await webhook(v3);
  await hasta('v3 revirtiéndose', async () => (await despliegue(v3)).estado === 'Revirtiendo');
  docker('kill', `${PROYECTO}-deployer-1`); docker('start', `${PROYECTO}-deployer-1`);
  comprobar((await terminado(v3)).estado === 'Revertido', 'al volver termina la vuelta atrás');
  await espera(2000);
  comprobar((await api('/despliegues'))[0].sha === v3 && (await pedir('/')).texto.startsWith('v1') && contenedores().length === 1, 'no repite v3: sigue v1, sin restos');

  console.log('Caída después del despliegue');
  avisos.length = 0; // Con la vigilancia a 1 s, las versiones que han enfermado antes también cuentan como caídas.
  await pedir('/mala'); await hasta('aviso de caída', async () => avisos.some(a => a.estado === 'Caida')); await espera(3000);
  await pedir('/buena'); await hasta('aviso de recuperación', async () => avisos.some(a => a.estado === 'Recuperada'));
  comprobar(avisos.map(a => a.estado).join() === 'Caida,Recuperada', 'un aviso al caer y otro al volver');
}

async function github() {
  const esperando = sha => hasta('espera de tests', async () => (await despliegue(sha)).estado === 'EsperandoTests');
  const v1 = subir('v1'); await webhook(v1); await esperando(v1);
  tests[v1] = null; await espera(2500);
  comprobar((await despliegue(v1)).estado === 'EsperandoTests' && contenedores().length === 0, 'con los tests en marcha no construye');
  tests[v1] = 'success';
  comprobar((await terminado(v1)).estado === 'Completado', 'al pasar, despliega v1');
  await hasta('estado final de v1', async () => estados.length === 3);
  comprobar(estados.join() === [`${v1} pending`, `${v1} pending`, `${v1} success`].join(), 'publica el estado en el commit');
  empezarCarga();

  const v2 = subir('v2'); tests[v2] = 'failure'; await webhook(v2);
  const d2 = await terminado(v2);
  comprobar(d2.estado === 'Fallido' && d2.motivo.includes('CI (failure)'), 'con tests fallidos no despliega v2');
  await hasta('estado final de v2', async () => estados.at(-1) === `${v2} failure`);

  const v3 = subir('v3'); tests[v3] = null; await webhook(v3); await esperando(v3);
  const v4 = subir('v4'); tests[v4] = null; await webhook(v4);
  comprobar((await terminado(v3)).estado === 'Cancelado', 'abandona v3 al llegar v4');
  await esperando(v4); githubCaido = true; await espera(2500);
  comprobar((await despliegue(v4)).estado === 'EsperandoTests', 'con GitHub caído sigue esperando');
  tests[v4] = 'success'; githubCaido = false;
  await hasta('v4 construyéndose', async () => (await despliegue(v4)).estado !== 'EsperandoTests'); githubCaido = true;
  comprobar((await terminado(v4)).estado === 'Completado' && (await pedir('/')).texto.startsWith('v4'), 'v4 llega a producción aunque no se pueda publicar su estado');
  await api(`/aplicaciones/${APP}/desplegar?sha=${v1}`, 'POST');
  await hasta('v1 a mano', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v1 && d.estado === 'Completado'; }); comprobar(true, 'a mano no espera a los tests');
}

async function migraciones() {
  const registro = async sha => api(`/despliegues/${(await despliegue(sha)).id}/log`);
  const v1 = subir('v1'); await webhook(v1); comprobar((await terminado(v1)).estado === 'Completado', 'v1 completado');
  comprobar((await pedir('/')).texto.endsWith('se$creta'), 'v1 recibe la variable de AppConfig');
  comprobar((await registro(v1)).includes('migra v1 con clave'), 'la migración también, y su salida queda en el log');
  comprobar(!(await registro(v1)).includes('se$creta'), 'el log no muestra el secreto');
  empezarCarga();

  const v2 = subir('v2', true, { migracion: 'mal' }); await webhook(v2);
  comprobar((await terminado(v2)).estado === 'Fallido' && (await pedir('/')).texto.startsWith('v1') && contenedores().length === 1, 'si la migración falla, sigue v1 y no quedan restos');

  appConfigCaido = true; const v3 = subir('v3'); await webhook(v3);
  const d3 = await terminado(v3); appConfigCaido = false;
  comprobar(d3.estado === 'Fallido' && d3.motivo.includes('AppConfig') && (await pedir('/')).texto.startsWith('v1'), 'si AppConfig no responde, sigue v1');

  const v4 = subir('v4', true, { migracion: 'lenta' }); await webhook(v4);
  await hasta('v4 migrando', async () => (await despliegue(v4)).estado === 'Migrando' && contenedores().includes(`zd-${APP}-migracion`)); await espera(1000);
  docker('kill', `${PROYECTO}-deployer-1`); docker('start', `${PROYECTO}-deployer-1`);
  await hasta('v4 recuperado', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v4 && d.estado === 'Completado'; });
  comprobar((await registro(v4)).includes('se espera a que acabe') && contenedores().length === 1, 'tras una caída no interrumpe la migración en marcha');

  await api(`/aplicaciones/${APP}/desplegar?sha=${v1}`, 'POST');
  await hasta('v1 de nuevo', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v1 && d.estado === 'Completado'; });
  comprobar(!(await registro(v1)).includes('migra v1'), 'al volver a v1 no ejecuta su migración');
}

let codigo = 0;
try {
  if (!process.argv.includes('--sin-build')) ejecutar('docker', ['build', '-q', '-t', IMAGEN, raiz]);
  compose('up', '-d', '--no-build');
  await hasta('entrada del webhook', async () => (await pedir('/webhooks/github', { host: 'deploy.localhost', metodo: 'POST' })).estado === 401);
  await GRUPOS[grupo]();
  if (carga) await terminarCarga();
  console.log('\nTODO CORRECTO');
} catch (error) {
  codigo = 1; console.error('\n' + error.message, error.stderr ?? '');
  if (process.env.GITHUB_ACTIONS) console.log(`\n::error title=E2E ${grupo}::${error.message.replaceAll('\n', ' ')}`); // Se ve en el PR sin abrir el log.
  try { for (const d of (await api('/despliegues')).slice(0, 3)) console.error(d.sha.slice(0, 8), d.estado, d.motivo); } catch { }
  try { console.error(docker('logs', '--tail', '25', `${PROYECTO}-deployer-1`)); console.error(ejecutar('docker', ['logs', '--tail', '8', `${PROYECTO}-proxy-1`], { stdio: ['ignore', 'pipe', 'inherit'] })); } catch { }
} finally {
  carga = false; receptor.close();
  try { for (const c of contenedores()) docker('rm', '-f', c); compose('down', '-v', '-t', '2'); } catch (e) { console.error(e.message); }
  try { for (const i of new Set(docker('images', '--filter', `label=zerodeployer.app=${APP}`, '--format', '{{.Repository}}:{{.Tag}}').split('\n').filter(Boolean))) docker('rmi', i); } catch (e) { console.error(e.message); }
  rmSync(dir, { recursive: true, force: true, maxRetries: 5 });
}
process.exit(codigo);

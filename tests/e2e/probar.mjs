// Prueba de extremo a extremo con Docker real: node tests/e2e/probar.mjs
// Usa nombres, red y puertos propios, y borra al terminar todo lo que crea.
import { execFileSync } from 'node:child_process';
import { createHmac, randomBytes } from 'node:crypto';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const raiz = join(import.meta.dirname, '../..'), dir = mkdtempSync(join(tmpdir(), 'zd-e2e-'));
const APP = 'zd-e2e-demo', PROXY = 8180, API = 9180, AVISOS = 9181, secreto = randomBytes(32).toString('hex'), token = randomBytes(32).toString('hex');
const ejecutar = (programa, args, opciones = {}) => execFileSync(programa, args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'], ...opciones }).trim();
const docker = (...args) => ejecutar('docker', args);
const git = (...args) => ejecutar('git', ['-C', join(dir, 'codigo'), '-c', 'user.name=e2e', '-c', 'user.email=e2e@example.com', '-c', 'core.autocrlf=false', ...args]);
const espera = ms => new Promise(r => setTimeout(r, ms));
const comprobar = (condicion, que) => { if (!condicion) throw new Error('FALLA: ' + que); console.log('  ok  ' + que); };
async function hasta(que, prueba, segundos = 45) {
  for (const fin = Date.now() + segundos * 1000; Date.now() < fin; await espera(250)) { const r = await prueba().catch(() => null); if (r) return r; }
  throw new Error('No llega: ' + que);
}

// ---------- Aplicación de prueba ----------
mkdirSync(join(dir, 'repos')); mkdirSync(join(dir, 'codigo'));
writeFileSync(join(dir, 'gitconfig'), '[safe]\n\tdirectory = *\n');
writeFileSync(join(dir, 'codigo/Dockerfile'), 'FROM node:22-alpine\nWORKDIR /app\nCOPY . .\nCMD ["node","app.js"]\n');
writeFileSync(join(dir, 'codigo/app.js'), `
const http = require('http'), { version, sana } = require('./version.json'), inicio = Date.now();
console.log('arranca', version);
const servidor = http.createServer((p, r) => {
  if (p.url === '/health') { r.statusCode = sana && Date.now() - inicio > 1500 ? 200 : 503; return r.end(); }
  setTimeout(() => r.end(version + ' ' + process.env.SALUDO), p.url === '/lenta' ? 3000 : 5);
}).listen(3000);
process.on('SIGTERM', () => servidor.close(() => process.exit(0)));
`);
git('init', '-q', '-b', 'main');
ejecutar('git', ['init', '-q', '--bare', '-b', 'main', join(dir, 'repos/demo.git')]);
function subir(version, sana = true) {
  writeFileSync(join(dir, 'codigo/version.json'), JSON.stringify({ version, sana }));
  git('add', '-A'); git('commit', '-q', '-m', version); git('push', '-q', join(dir, 'repos/demo.git'), 'main');
  return git('rev-parse', 'HEAD');
}

// ---------- Configuración del deployer ----------
writeFileSync(join(dir, 'aplicaciones.json'), JSON.stringify({ Aplicaciones: [{
  Nombre: APP, Repositorio: 'ofm/demo', Url: 'file:///repos/demo.git', Dominios: ['demo.localhost'], PuertoInterno: 3000, PuertoBlue: 8181, PuertoGreen: 8182,
  SaludIntervaloSegundos: 1, SaludTimeoutSegundos: 6, DrenajeSegundos: 4, ParadaSegundos: 5, Variables: { SALUDO: 'hola "mundo" $HOME' }
}] }));
writeFileSync(join(dir, 'extra.json'), JSON.stringify({ services: { deployer: {
  extra_hosts: ['host.docker.internal:host-gateway'],
  volumes: [`${join(dir, 'aplicaciones.json')}:/config/aplicaciones.json:ro`, `${join(dir, 'repos')}:/repos:ro`, `${join(dir, 'gitconfig')}:/root/.gitconfig:ro`]
} } }));
const compose = (...args) => ejecutar('docker', ['compose', '-p', 'zd-e2e', '-f', join(raiz, 'docker-compose.yml'), '-f', join(dir, 'extra.json'), ...args], { env: { ...process.env,
  SECRETO_WEBHOOK: secreto, TOKEN_API: token, HTTPS: 'false', DOMINIO_WEBHOOK: 'deploy.localhost', RED: 'zd-e2e', PUERTO_HTTP: String(PROXY), PUERTO_HTTPS: '8443', PUERTO_API: String(API),
  AVISOS_WEBHOOK: `http://host.docker.internal:${AVISOS}/`, TELEGRAM_TOKEN: '', TELEGRAM_CHAT: '' } });

// ---------- Clientes ----------
function pedir(ruta, { puerto = PROXY, host = 'demo.localhost', metodo = 'GET', cabeceras = {}, cuerpo } = {}) {
  return new Promise((bien, mal) => {
    const p = http.request({ host: '127.0.0.1', port: puerto, path: ruta, method: metodo, headers: { Host: host, ...cabeceras }, timeout: 15000 }, r => {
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

const avisos = [];
const receptor = http.createServer((p, r) => { let t = ''; p.on('data', d => t += d); p.on('end', () => { avisos.push(JSON.parse(t)); r.end(); }); }).listen(AVISOS);
let carga = false; const fallos = []; let peticiones = 0;
async function cargar(ruta) {
  while (carga) {
    try { const r = await pedir(ruta); peticiones++; if (r.estado !== 200) fallos.push(`${ruta} ${r.estado}`); } catch (e) { fallos.push(`${ruta} ${e.message}`); }
    await espera(10);
  }
}

let codigo = 0;
try {
  const v1 = subir('v1');
  compose('up', '-d', ...(process.argv.includes('--sin-build') ? [] : ['--build']));
  await hasta('entrada del webhook', async () => (await pedir('/webhooks/github', { host: 'deploy.localhost', metodo: 'POST' })).estado === 401);

  console.log('Seguridad');
  comprobar((await webhook(v1, 'sha256=' + '0'.repeat(64))).estado === 401, 'rechaza una firma falsa');
  comprobar((await pedir('/api/despliegues', { puerto: API })).estado === 401, 'la API exige su token');
  comprobar((await pedir('/api/despliegues', { host: 'deploy.localhost', cabeceras: { Authorization: 'Bearer ' + token } })).texto === '', 'el proxy no publica la API');

  console.log('Primer despliegue');
  comprobar((await webhook(v1)).estado === 202, 'acepta el push');
  comprobar((await terminado(v1)).estado === 'Completado', 'v1 completado');
  comprobar((await pedir('/')).texto === 'v1 hola "mundo" $HOME', 'responde v1 con sus variables de entorno');

  console.log('Blue-green con tráfico');
  carga = true; const clientes = ['/', '/', '/', '/', '/lenta', '/lenta', '/lenta'].map(cargar);
  const v2 = subir('v2'); await webhook(v2);
  await hasta('verificación', async () => (await despliegue(v2)).estado === 'Verificando');
  comprobar((await pedir('/')).texto.startsWith('v1'), 'mientras se verifica Green, responde v1');
  comprobar((await pedir('/', { puerto: 8182 })).texto.startsWith('v2'), 'Green ya se puede mirar en su puerto');
  comprobar((await terminado(v2)).color === 'Green', 'v2 completado en Green');
  comprobar((await pedir('/')).texto.startsWith('v2'), 'responde v2');
  comprobar(contenedores().join() === `zd-${APP}-green`, 'Blue eliminado');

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
  await hasta('aviso', async () => avisos.length > 0);
  comprobar(avisos.length === 1 && avisos[0].sha === v6, 'un aviso, el de v6');

  console.log('Volver atrás');
  await webhook(v2); comprobar((await hasta('webhook repetido', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v2 && d.terminado && d; })).estado === 'Cancelado', 'un webhook antiguo repetido no despliega nada');
  await api(`/aplicaciones/${APP}/desplegar?sha=${v2}`, 'POST');
  await hasta('v2 de nuevo', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v2 && d.estado === 'Completado'; });
  comprobar((await pedir('/')).texto.startsWith('v2'), 'a mano sí: responde v2 otra vez');

  console.log('Deployer caído a mitad');
  const v7 = subir('v7'); await webhook(v7);
  await hasta('v7 verificándose', async () => (await despliegue(v7)).estado === 'Verificando');
  docker('kill', 'zd-e2e-deployer-1'); await espera(1000);
  comprobar((await pedir('/')).texto.startsWith('v2'), 'sin deployer, la aplicación sigue respondiendo');
  docker('start', 'zd-e2e-deployer-1');
  await hasta('v7 recuperado', async () => { const d = (await api('/despliegues'))[0]; return d.sha === v7 && d.estado === 'Completado'; });
  comprobar((await pedir('/')).texto.startsWith('v7') && contenedores().length === 1, 'al volver repite el despliegue y no deja restos');

  carga = false; await Promise.all(clientes);
  comprobar(fallos.length === 0, `${peticiones} peticiones durante todos los despliegues, ${fallos.length} fallidas ${fallos.slice(0, 5).join(' | ')}`);

  console.log('Proxy reiniciado');
  docker('restart', '-t', '2', 'zd-e2e-proxy-1');
  await hasta('proxy de vuelta', async () => (await pedir('/')).texto.startsWith('v7'), 15); comprobar(true, 'conserva las rutas');
  const v8 = subir('v8'); await webhook(v8); comprobar((await terminado(v8)).estado === 'Completado', 'y sigue aceptando despliegues');
  console.log('\nTODO CORRECTO');
} catch (error) {
  codigo = 1; console.error('\n' + error.message, error.stderr ?? '');
  try { for (const d of (await api('/despliegues')).slice(0, 3)) console.error(d.sha.slice(0, 8), d.estado, d.motivo); } catch { }
  try { console.error(docker('logs', '--tail', '25', 'zd-e2e-deployer-1')); console.error(ejecutar('docker', ['logs', '--tail', '8', 'zd-e2e-proxy-1'], { stdio: ['ignore', 'pipe', 'inherit'] })); } catch { }
} finally {
  carga = false; receptor.close();
  try { for (const c of contenedores()) docker('rm', '-f', c); compose('down', '-v', '-t', '2'); } catch (e) { console.error(e.message); }
  try { for (const i of new Set(docker('images', '--filter', `label=zerodeployer.app=${APP}`, '--format', '{{.Repository}}:{{.Tag}}').split('\n').filter(Boolean))) docker('rmi', i); } catch (e) { console.error(e.message); }
  rmSync(dir, { recursive: true, force: true, maxRetries: 5 });
}
process.exit(codigo);

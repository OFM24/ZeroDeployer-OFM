# ZeroDeployer-OFM

Mini-PaaS que despliega tus aplicaciones sin cortes al hacer `git push`. Blue-green con Docker, Caddy como proxy inverso y ASP.NET Core 10.

## Qué hace con cada push

1. **Valida** la firma `X-Hub-Signature-256` (HMAC-SHA256) sobre el contenido exacto y en tiempo constante.
2. **Encola** el commit. Cada aplicación despliega de uno en uno; si llegan varios mientras tanto, solo espera el último.
3. **Construye** `mi-app:<sha>` desde ese commit en un directorio temporal.
4. **Arranca Green** con sus variables de entorno, sin tráfico público.
5. **Comprueba** la ruta de salud cada 2 s durante 30 s como máximo. Solo vale un `200`.
   - Si falla, guarda los logs, borra Green y avisa. Blue no se ha tocado.
6. **Cambia el tráfico** en una sola operación y sin recargar Caddy, que cortaría las conexiones que llegan en ese momento.
7. **Drena**: espera 30 s, envía `SIGTERM` a Blue y lo borra.
   - Si Green falla tres comprobaciones seguidas en ese tiempo, el tráfico vuelve a Blue, Green se borra y se avisa.

En el siguiente despliegue los colores se intercambian. Los tiempos se ajustan por aplicación.

## Puesta en marcha

En un servidor Linux con Docker, o en local con Docker Desktop:

1. Copia `.env.example` a `.env` y `aplicaciones.example.json` a `aplicaciones.json`, y rellénalos. Para probar en local, pon `HTTPS=false` y usa dominios `*.localhost`.
2. Ejecuta `docker compose up -d --build`.
3. En GitHub, en *Settings → Webhooks* del repositorio, añade `https://<DOMINIO_WEBHOOK>/webhooks/github`, tipo `application/json`, el secreto de `SECRETO_WEBHOOK` y solo el evento *push*.

El primer despliegue se puede lanzar sin esperar a un push:

```bash
curl -X POST -H "Authorization: Bearer $TOKEN_API" http://localhost:9000/api/aplicaciones/appconfig/desplegar
```

Tras cambiar `aplicaciones.json` o `.env`, ejecuta `docker compose up -d --force-recreate deployer` (`restart` no relee `.env`). Las variables nuevas se aplican en el siguiente despliegue.

## Panel

Ábrelo en `http://localhost:9000` y entra con `TOKEN_API`. Muestra qué color recibe el tráfico en cada aplicación, si responde, el historial y el log de cada despliegue en directo. También despliega la rama o un commit concreto, y vuelve a una versión anterior.

Está en `web`, con React y los componentes de UI-OFM (incluidos en `web/vendor`). Docker lo compila con lo demás. Para desarrollarlo contra un ZeroDeployer en marcha: `cd web`, `npm ci` y `npm run dev`; con otra dirección, define antes `API`.

Solo escucha en el propio servidor. Desde otro equipo, abre antes un túnel: `ssh -L 9000:localhost:9000 usuario@servidor`.

## Qué necesita una aplicación

- Un `Dockerfile` en el repositorio.
- Una ruta de salud que responda `200` solo cuando ya puede atender.
- Terminar las peticiones en curso al recibir `SIGTERM`. ASP.NET Core ya lo hace.
- Convivir unos segundos con su versión anterior. **Los cambios de base de datos tienen que ser compatibles con las dos.**

## AppConfig y SSO

`aplicaciones.example.json` trae las dos. El SSO lee sus ajustes de AppConfig, así que el orden importa:

1. Arranca las bases de datos: `docker compose up -d mysql` en AppConfig-OFM y `docker compose up -d mysql redis` en SSO-OFM. Crean las redes `appconfig_default` y `sso-ofm_default` (la segunda toma el nombre de la carpeta).
2. Despliega `appconfig` y crea en su panel el proyecto y la API key del SSO, como explica el README de SSO-OFM.
3. Pon la key en `.env` (`SSO_APPCONFIG_KEY`), ejecuta `docker compose up -d --force-recreate deployer` y despliega `sso`.

`172.16.0.0/12` cubre las redes que Docker suele crear, de donde llega el tráfico del proxy. Compruébalo con `docker network inspect zerodeployer` y cámbialo si usas otro rango.

## Ajustes de cada aplicación

| Ajuste | Por defecto | |
| --- | --- | --- |
| `Nombre`, `Repositorio`, `Dominios` | Obligatorios | |
| `Rama` | `main` | |
| `TokenGit` | | Token de GitHub limitado al repositorio. *Contents: read* si es privado, y los permisos de las dos filas siguientes |
| `EsperarTests` | `false` | Un push solo se despliega si pasan sus GitHub Actions (*Actions: read*) |
| `PublicarEstado` | `false` | Muestra en cada commit cómo va su despliegue (*Commit statuses: write*) |
| `TestsTimeoutMinutos`, `TestsIntervaloSegundos` | `20`, `15` | |
| `Dockerfile` | `Dockerfile` | |
| `PuertoInterno` | `8080` | Donde escucha la aplicación dentro del contenedor |
| `PuertoBlue`, `PuertoGreen` | | Publican cada color en `127.0.0.1` para mirarlo desde el servidor. El tráfico no pasa por ellos |
| `RutaSalud`, `SaludIntervaloSegundos`, `SaludTimeoutSegundos` | `/health`, `2`, `30` | |
| `DrenajeSegundos`, `ParadaSegundos` | `30`, `30` | Espera antes del `SIGTERM`, durante la que se puede volver atrás, y margen antes de forzar la parada |
| `BuildTimeoutMinutos` | `15` | |
| `MemoriaMb`, `Cpus` | `512`, `1` | Límite de cada contenedor. Si supera la memoria, se reinicia. Durante un despliegue conviven dos |
| `Capacidades` | | Permisos de Linux que necesita la aplicación, por ejemplo `["SETUID", "SETGID"]`. Los contenedores arrancan sin ninguno, sin poder ganarlos y con 512 procesos como mucho |
| `Redes` | | Redes de Docker adicionales, como la de su base de datos |
| `Variables` | | Variables de entorno |
| `AppConfigUrl`, `AppConfigKey` | | Lee más variables de AppConfig en cada despliegue. Usa `https`: viajan secretos |
| `ComandoMigracion`, `MigracionTimeoutMinutos` | Ninguno, `10` | Lista con el comando, por ejemplo `["--migrar"]`. Sustituye al `CMD` de la imagen, no a su `ENTRYPOINT` |

## Esperar a los tests

Con `EsperarTests`, el push se queda en `EsperandoTests` hasta que terminan todos los flujos de GitHub Actions lanzados por ese push:

- **Si alguno falla, no aparece ninguno o vence el plazo, no se despliega** y se avisa. Tras relanzarlos en GitHub, despliega a mano: no llega otro webhook.
- **Si la rama avanza mientras tanto**, se abandona ese commit y se sigue con el nuevo.
- **Los despliegues a mano no esperan**, para poder volver atrás con urgencia.

## Secretos y variables

Cualquier texto de `aplicaciones.json` puede llevar `${NOMBRE}`, que se sustituye por ese valor de `.env`. Si falta, el deployer no arranca y dice cuál es. Para un `${` literal, escribe `$${`.

Con `AppConfigUrl` y `AppConfigKey`, además, cada despliegue lee las variables de AppConfig: `Correo:Servidor` llega como `Correo__Servidor`.

- Si una está en los dos sitios, gana la de `aplicaciones.json`.
- Si AppConfig no responde, el despliegue falla y producción no se toca.
- Un cambio en AppConfig se aplica en el siguiente despliegue. Al volver a un commit anterior se usan los valores de ahora.
- Los flags no se incluyen: cambian sin desplegar, así que léelos con el SDK.
- El propio AppConfig no puede usarlo: necesita sus secretos antes de arrancar.

## Migraciones

`ComandoMigracion` se ejecuta con la imagen nueva, sus variables y sus redes, antes de arrancarla. Si falla, no se despliega.

- **La versión anterior sigue atendiendo durante y después de la migración**, así que los cambios tienen que servir para las dos.
- **Tiene que poder repetirse**: si el deployer se reinicia a mitad, espera a que acabe la que estaba en marcha y la vuelve a lanzar.
- **No se ejecuta al volver a un commit anterior**, y ninguna vuelta atrás deshace la base de datos.

## Uso del servidor

En `.env`, para todas las aplicaciones:

- `BUILDS_SIMULTANEOS` (1): los demás builds esperan su turno. Un build no tiene límite propio de memoria.
- `DESPLIEGUES_CONSERVADOS` (50): historial y logs de cada aplicación. La salida de un build se recorta a 5 MB.
- `CACHE_BUILD_GB` (10): **la caché de build de Docker es de todo el servidor**, así que también se recorta la de otros builds. No borra imágenes, contenedores ni volúmenes ajenos. Con 0 no se limpia.

## API

En `127.0.0.1:9000`, con `Authorization: Bearer <TOKEN_API>`. El proxy solo publica el webhook: ni la API ni el panel.

| Ruta | Uso |
| --- | --- |
| `GET /api/aplicaciones` | Color activo, versión de cada color y salud |
| `GET /api/despliegues?aplicacion=` | Los 50 últimos |
| `GET /api/despliegues/{id}`, `GET …/{id}/log` | Detalle, y log con el build y los errores. Con `?desde=`, solo a partir de ese carácter |
| `POST /api/aplicaciones/{nombre}/desplegar?sha=` | Despliega la rama o, con `sha`, vuelve a ese commit. Si su imagen se conserva (las 5 últimas), no se reconstruye |

## Arquitectura

| Proyecto | Contenido | Depende de |
| --- | --- | --- |
| `ZeroDeployer.Domain` | `Aplicacion`, `CommitSha` y `Despliegue` con sus estados. Si existe uno, es válido | Nada |
| `ZeroDeployer.Application` | Los casos de uso (`SolicitarDespliegue`, `Desplegar` y sus fases, `Recuperar`, `Vigilar` y las consultas), `Cola` y los puertos | `Domain` |
| `ZeroDeployer.Api` | Entrada web, panel y adaptadores: webhook de GitHub, git, Docker, Caddy, sonda, avisos y ficheros | Todos |

- **Los endpoints y los servicios de fondo solo hablan con los casos de uso.** `Composicion` decide qué adaptador hay detrás de cada puerto, y un test lo vigila.
- **Los tipos del panel (`web/src/tipos.ts`) se escriben a mano**, y un test falla si dejan de coincidir con lo que responde la API (`Respuestas.cs`).
- **El proxy es un contenedor aparte.** Reiniciar o actualizar el deployer no corta el tráfico.
- **El destino del tráfico es un fichero que Caddy lee en cada petición**, en el volumen que comparte con el deployer. Es la única fuente de verdad sobre qué color está activo.
- **Caddy solo se recarga al crear una aplicación o cambiar sus dominios.** En ese instante puede cortarse alguna conexión nueva, también de otras aplicaciones.
- **Si el deployer se cae a mitad**, al volver borra lo que quedó a medias y repite el despliegue.
- **La vuelta atrás automática solo cubre el drenaje.** Después, la versión anterior ya no existe: cada 30 s se comprueba la activa y se avisa si cae y cuando vuelve, sin tocar nada.
- **La vuelta atrás no deshace la base de datos.**
- **Un webhook repetido no puede devolver un commit antiguo:** solo se despliega si es la punta de la rama.

## Seguridad

- **El deployer controla Docker, y eso equivale a ser root en el servidor.** Quien pueda hacer push a una rama desplegada ejecuta código en él: protege esas ramas.
- **Los secretos van en `.env`, en texto plano.** Está en `.gitignore`, igual que `aplicaciones.json`. En el servidor: `chmod 600 .env aplicaciones.json`.
- Los avisos no incluyen logs, porque podrían contener secretos.
- Las aplicaciones comparten red con el proxy y se ven entre ellas. No sirve para alojar código de terceros.

## Límites conocidos

- Un solo servidor y una sola instancia del deployer.
- Sin volúmenes: las aplicaciones deben guardar sus datos fuera, por ejemplo en una base de datos.
- Las conexiones largas (SSE, WebSocket) se cortan al retirar la versión antigua, y el cliente tiene que reconectar.

## Tests

`dotnet test` no necesita Docker, ni `npm test` en `web`, que prueba el panel. `node tests/e2e/probar.mjs` sí: levanta todo con nombres, red y puertos propios, despliega con tráfico continuo, provoca fallos y lo borra al terminar. Sus grupos corren a la vez; para lanzar uno solo, añade su nombre (`trafico`, `reinicios`, `reversion`, `github`, `migraciones`). GitHub Actions ejecuta todo en cada PR, y comprueba el formato: antes de subir cambios, `dotnet tool restore` y `dotnet csharpier format src tests`, y en `web`, `npm run formato`.

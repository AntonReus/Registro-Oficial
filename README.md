# Plataforma de Registro Masivo de Alta Concurrencia

<img width="1845" height="1058" alt="image" src="https://github.com/user-attachments/assets/0f4a1f8f-3eff-4f00-a81d-d023e121f3e9" />

MVP de portafolio para registro de eventos con alta demanda. La sala de espera distribuye el acceso mediante tickets en Redis; la API valida y reserva cupo atómicamente, publica el registro en RabbitMQ y responde `202 Accepted`. Un worker persiste el mensaje en MySQL y el frontend consulta el estado hasta completar el procesamiento.

> **Estado del proyecto:** implementación local demostrable; no se afirma que soporte miles de usuarios hasta publicar resultados de pruebas reproducibles. La capacidad validada depende del entorno y de los límites configurados.

## Arquitectura

```text
React + Nginx
     │
     ├── sala de espera FIFO y admisiones con lease ── Redis
     │
     └── API .NET 8 ── validación / rate limit / reserva atómica
                           │
                       RabbitMQ ── worker .NET ── MySQL
```

## Arranque local

Requiere Docker Desktop con Docker Compose:

```powershell
docker compose up --build
```

Abre <http://localhost:3000>. La API y su health check están en <http://localhost:8080> y <http://localhost:8080/health>. Los puertos de desarrollo se enlazan a `127.0.0.1`, no a todas las interfaces de red.

Para desarrollo separado, inicia la infraestructura con `docker compose up mysql redis rabbitmq`, ejecuta la API desde `src/Registration.Api` con `dotnet run` y el frontend desde `frontend` con `npm install` y `npm run dev`.

## API

- `POST /api/waiting-room` crea un ticket FIFO y devuelve `202`.
- `GET /api/waiting-room/{ticket}` devuelve posición o admisión. Los accesos admitidos expiran según `WaitingRoom:LeaseSeconds`.
- `POST /api/registrations` requiere `X-Waiting-Room-Ticket`, valida datos y cupo, encola y responde `202`.
- `GET /api/registrations/{id}` consulta `queued` o `completed`.
- `GET /health` comprueba disponibilidad del proceso.

La API limita por IP la creación de tickets y el envío de registros. Los valores predeterminados son 30 tickets y 1000 envíos por minuto; se configuran con `RateLimiting:WaitingRoomPermitLimit` y `RateLimiting:IngestionPermitLimit`. En Compose, Nginx reenvía la IP del cliente y el entorno de desarrollo confía en ese proxy. En producción, configura solo proxies confiables en `ForwardedHeaders:KnownProxies`; nunca habilites confianza indiscriminada en encabezados reenviados desde clientes públicos. El límite es local al proceso, no distribuido. La capacidad por evento, el máximo de usuarios admitidos simultáneamente y la duración de sus leases se ajustan con `Registration:CapacityPerEvent`, `WaitingRoom:MaxActive` y `WaitingRoom:LeaseSeconds`.

## Prueba de carga

Con la plataforma arriba y [k6](https://k6.io/) instalado:

```powershell
k6 run tests/load/registrations.js
```

La prueba escala hasta 200 usuarios virtuales; `BASE_URL` y `EVENT_ID` permiten cambiar destino y evento. Se miden aceptación, fallos HTTP y latencia p95. No se incluyen resultados ficticios: ejecútala contra el entorno objetivo y registra fecha, configuración del equipo, commit, umbrales y resumen de k6 aquí antes de publicar afirmaciones de rendimiento.

El rate limit predeterminado de la sala es 30 tickets/minuto por IP. Como k6 suele generar carga desde una sola IP, para medir el flujo de carga local (en lugar del rate limit) puedes elevar ese límite temporalmente:

<img width="1864" height="884" alt="image" src="https://github.com/user-attachments/assets/5d89c6bb-fa56-4931-976a-9d8e2cfc0a3a" />

```powershell
$env:WAITING_ROOM_PERMIT_LIMIT = "1000"
docker compose up -d --force-recreate api
k6 run tests/load/registrations.js
Remove-Item Env:WAITING_ROOM_PERMIT_LIMIT
docker compose up -d --force-recreate api
```

Al terminar, el límite vuelve a 30/minuto. Este ajuste es solo para la prueba local; el rate limit de ingesta sigue aplicando.

| Ejecución | Commit | VUs máx. | Tasa de error | p95 | Entorno |
|---|---|---:|---:|---:|---|
| Pendiente | — | — | — | — | — |

## Consideraciones para producción

La configuración de Compose es únicamente local: cambia credenciales, aplica TLS y secretos gestionados, añade migraciones versionadas, métricas/alertas y políticas de retención. El rate limiter incluido en ASP.NET Core es por proceso; para varias réplicas, añade limitación distribuida en el edge (por ejemplo API Gateway/WAF) además de la sala de espera Redis. Los registros de desarrollo usan `EnsureCreated`; sustituirlo por migraciones antes de evolucionar el esquema en producción. La restricción única por evento y correo previene duplicados en persistencia.

## Para presentar en una entrevista

- Explica por qué la API responde `202` y qué componente hace el trabajo después.
- Muestra el comportamiento al llenar la capacidad del evento y al repetir un correo.
- Presenta resultados de k6 solo después de ejecutarlos y describe los límites del experimento.
- Aclara las diferencias entre este MVP y producción: resiliencia de dependencias, métricas, reintentos/DLQ, migraciones y limitación distribuida.

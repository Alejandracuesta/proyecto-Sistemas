# Quiz Arena

Juego de preguntas tipo trivial, multijugador, con modo **individual** y **por equipos**.
Aplicación distribuida en .NET 10: un **servidor REST** (ASP.NET Core + SQLite) y un
**cliente Windows Forms** que se ejecuta una vez por jugador.

Esquema de la arquitectura y requisitos: [`Arquitectura_QuizArena.pdf`](Arquitectura_QuizArena.pdf).

## Cómo ejecutarlo

1. Abrir `QuizArena.sln` en Visual Studio 2026 (.NET 10).
2. Elegir el perfil de inicio **«Quiz Arena - Servidor y cliente»** y pulsar ▶.
   El servidor crea la base de datos `quizarena.db` y carga las 112 preguntas la primera vez,
   y abre Swagger en `http://localhost:5080/swagger`.
3. Para más jugadores, abrir más ventanas del cliente (`QuizArena.Cliente.exe`), una por jugador.

Desde consola: `dotnet run --project QuizArena.Servidor` y después `dotnet run --project QuizArena.Cliente`.

## Cómo se juega

1. Registrarse o iniciar sesión (contraseña de 6 a 64 caracteres).
2. Crear una sala (pública o privada, individual o por equipos, 5/10/15 preguntas y categoría)
   o unirse desde la lista de salas públicas o con el código de 8 caracteres.
3. Todos marcan «Estoy preparado» y el anfitrión pulsa «Iniciar partida».
4. Cuenta atrás de 3 s → pregunta → resultados (5 s) → … → clasificación final con podio.
   El anfitrión puede pedir **revancha**.
5. En la sala hay un **chat**, **música de fondo** (botón «♪ Silenciar») y sonidos al elegir, acertar y fallar.

**Puntos.** Fácil 100, media 200 y difícil 300. En individual, cuanto antes se responde más puntos
(del 100 % al 50 % del plazo). Racha: +50 desde el 3.er acierto seguido y +100 desde el 5.º.
**Equipos** (4 a 12 jugadores, equipos de 2 o 3): cada uno vota, el voto se puede cambiar y la
respuesta solo cuenta si el equipo la confirma por **unanimidad**.

## API REST

Al ejecutar el servidor se abre **Swagger** (`http://localhost:5080/swagger`) con todas las rutas.
La API usa los cuatro verbos HTTP:

| Método | Ruta | Descripción |
| --- | --- | --- |
| POST | `/api/acceso/registrar` | Crear cuenta |
| POST | `/api/acceso/sesion` | Iniciar sesión (cookie) |
| DELETE | `/api/acceso/sesion` | Cerrar sesión |
| PUT | `/api/acceso/clave` | Cambiar la contraseña |
| DELETE | `/api/acceso/cuenta` | Borrar la propia cuenta |
| GET | `/api/categorias` | Categorías disponibles |
| GET | `/api/salas` | Salas públicas en espera |
| POST | `/api/salas` | Crear sala |
| GET | `/api/salas/{codigo}` | Estado de la sala, de la partida y chat |
| POST | `/api/salas/{codigo}/jugadores` | Unirse a la sala |
| DELETE | `/api/salas/{codigo}/jugadores` | Salir de la sala |
| DELETE | `/api/salas/{codigo}/jugadores/{jugadorId}` | Expulsar a un jugador (anfitrión) |
| PUT | `/api/salas/{codigo}/preparado` | Marcar o desmarcar «preparado» |
| POST | `/api/salas/{codigo}/partida` | Iniciar partida o revancha (anfitrión) |
| PUT | `/api/salas/{codigo}/respuesta` | Responder o cambiar el voto (A–D) |
| POST | `/api/salas/{codigo}/confirmacion` | Confirmar la respuesta del equipo |
| POST | `/api/salas/{codigo}/chat` | Escribir en el chat de la sala |

Errores: 400 datos no válidos, 401 sin sesión, 403 sin permiso, 404 no existe, 409 conflicto.

## Requisitos de la asignatura

1. **Servidor .NET REST**: ASP.NET Core 10 con API mínima, Entity Framework Core y Swagger.
2. **Requisitos y arquitectura**: este README y `Arquitectura_QuizArena.pdf`.
3. **Interfaz de usuario**: cliente Windows Forms.
4. **Comunicación SOA**: el cliente solo habla con el servidor mediante REST/JSON.
5. **Asincronía y recurso compartido**: todo el acceso a la red y a la base de datos es `async`;
   un servicio en segundo plano avanza las partidas cada 300 ms; la base de datos SQLite es el
   recurso compartido y un `SemaphoreSlim` hace que solo una operación la modifique a la vez
   (por ejemplo, 13 jugadores entrando a la vez en una sala de 12: entran 11 y 2 reciben 409).

## Estructura (unas 1.150 líneas de C#, comentarios incluidos)

```text
QuizArena.Servidor/   Program.cs (endpoints), Motor.cs (reglas y supervisor),
                      Modelos.cs (entidades y DbContext), Contratos.cs (DTO), Datos/preguntas.json
QuizArena.Cliente/    AccesoForm, LobbyForm, SalaForm (sala, partida, podio y chat), Api.cs, Estilo.cs (colores, sonidos y música)
```

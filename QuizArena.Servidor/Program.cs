using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QuizArena.Contratos;
using QuizArena.Servidor;

// SERVIDOR REST (ASP.NET Core, Minimal API). Aquí se configura todo y se definen los endpoints.

// ---------- Configuración de servicios (inyección de dependencias) ----------
var builder = WebApplication.CreateBuilder(args);
// Base de datos SQLite en el archivo quizarena.db, junto al proyecto.
builder.Services.AddDbContext<QuizDb>(o => o.UseSqlite($"Data Source={Path.Combine(builder.Environment.ContentRootPath, "quizarena.db")}"));
// Semáforo único (Singleton) que protege la base de datos compartida: solo deja pasar a 1 a la vez.
builder.Services.AddSingleton(new SemaphoreSlim(1, 1));
builder.Services.AddHostedService<Supervisor>(); // tarea en segundo plano que mueve las partidas (Motor.cs)
builder.Services.AddOpenApi();                   // genera la descripción de la API para Swagger
builder.Services.AddAuthorization();
// Sesión con cookie: al iniciar sesión el servidor manda una cookie y el cliente la reenvía en cada petición.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    // Es una API: si no hay sesión respondemos 401/403 en vez de redirigir a una página de login.
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
var app = builder.Build();
app.UseAuthentication(); // lee la cookie y sabe quién eres
app.UseAuthorization();  // comprueba si puedes entrar a cada ruta

// Crear la base de datos y cargar las 112 preguntas la primera vez.
using (var ambito = app.Services.CreateScope())
{
    var db = ambito.ServiceProvider.GetRequiredService<QuizDb>();
    await db.Database.EnsureCreatedAsync(); // crea las tablas si no existen
    if (!await db.Preguntas.AnyAsync())
    {
        await using var json = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Datos", "preguntas.json"));
        db.Preguntas.AddRange((await JsonSerializer.DeserializeAsync<List<Pregunta>>(json, JsonSerializerOptions.Web))!);
        await db.SaveChangesAsync();
    }
}

// Swagger: documento OpenAPI y página para probar la API desde el navegador (se abre en /swagger).
app.MapOpenApi();
app.MapGet("/swagger", () => Results.Content("""
    <!DOCTYPE html><html><head><meta charset="utf-8"><title>Quiz Arena API</title>
    <link rel="stylesheet" href="https://unpkg.com/swagger-ui-dist@5/swagger-ui.css"></head>
    <body><div id="ui"></div><script src="https://unpkg.com/swagger-ui-dist@5/swagger-ui-bundle.js"></script>
    <script>SwaggerUIBundle({ url: '/openapi/v1.json', dom_id: '#ui' });</script></body></html>
    """, "text/html")).ExcludeFromDescription();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
var hasher = new PasswordHasher<Jugador>(); // cifra (hash) las contraseñas antes de guardarlas

// ---------- Acceso: cuentas y sesión ----------
// Cada endpoint recibe sus parámetros por inyección: el cuerpo JSON (DTO), la base de datos, el usuario (ClaimsPrincipal)...
// Los que escriben en la base de datos van dentro de Bloqueado(...) para usar el semáforo.

// POST: registrar un usuario nuevo -> 201 Created.
app.MapPost("/api/acceso/registrar", (Credenciales c, QuizDb db, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    string nombre = c.Nombre?.Trim() ?? "";
    if (nombre.Length is < 3 or > 20 || c.Clave is not { Length: >= 6 and <= 64 })
        return Error(400, "Nombre de 3 a 20 caracteres y contraseña de 6 a 64");
    if (await db.Jugadores.AnyAsync(j => j.Nombre == nombre)) return Error(409, "Ese nombre ya existe");
    var jugador = new Jugador { Nombre = nombre };
    jugador.Clave = hasher.HashPassword(jugador, c.Clave); // se guarda el hash, no la contraseña
    db.Jugadores.Add(jugador);
    await db.SaveChangesAsync();
    return Results.Created($"/api/jugadores/{jugador.Id}", new SesionDto(jugador.Id, jugador.Nombre));
}));

// POST: iniciar sesión. Si la contraseña es correcta se crea la cookie con el id y el nombre del jugador.
app.MapPost("/api/acceso/sesion", async (Credenciales c, QuizDb db, HttpContext http) =>
{
    var j = await db.Jugadores.SingleOrDefaultAsync(j => j.Nombre == (c.Nombre ?? "").Trim());
    if (j == null || hasher.VerifyHashedPassword(j, j.Clave, c.Clave ?? "") == PasswordVerificationResult.Failed)
        return Error(401, "Nombre o contraseña incorrectos");
    await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, j.Id.ToString()),
        new Claim(ClaimTypes.Name, j.Nombre)], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(new SesionDto(j.Id, j.Nombre));
});

// DELETE: cerrar sesión (borra la cookie).
app.MapDelete("/api/acceso/sesion", async (HttpContext http) => { await http.SignOutAsync(); return Results.NoContent(); });

// PUT: cambiar la contraseña. Hay que dar la actual para poder ponerla nueva.
app.MapPut("/api/acceso/clave", (CambioClaveDto c, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    var j = await db.Jugadores.FindAsync(Yo(u));
    if (j == null || hasher.VerifyHashedPassword(j, j.Clave, c.ClaveActual ?? "") == PasswordVerificationResult.Failed)
        return Error(401, "La contraseña actual no es correcta");
    if (c.ClaveNueva is not { Length: >= 6 and <= 64 }) return Error(400, "La contraseña nueva debe tener de 6 a 64 caracteres");
    j.Clave = hasher.HashPassword(j, c.ClaveNueva);
    await db.SaveChangesAsync();
    return Results.NoContent();
})).RequireAuthorization(); // solo con sesión iniciada

// DELETE: borrar la propia cuenta (usuario). Primero hay que salir de la sala; después se cierra la sesión.
app.MapDelete("/api/acceso/cuenta", (QuizDb db, HttpContext http, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    var j = await db.Jugadores.FindAsync(Yo(http.User));
    if (j == null) return Error(404, "La cuenta no existe");
    if (await EnAlgunaSala(db, j.Id)) return Error(409, "Sal antes de tu sala actual");
    db.Jugadores.Remove(j);
    await db.SaveChangesAsync();
    await http.SignOutAsync();
    return Results.NoContent();
})).RequireAuthorization();

// GET: lista de categorías de preguntas (para el desplegable al crear sala).
app.MapGet("/api/categorias", async (QuizDb db) => await db.Preguntas.Select(p => p.Categoria).Distinct().OrderBy(c => c).ToListAsync());

// ---------- Salas (todas requieren sesión) ----------
var salas = app.MapGroup("/api/salas").RequireAuthorization(); // prefijo común /api/salas

// GET: salas públicas que están esperando jugadores (lobby).
salas.MapGet("/", async (QuizDb db) => await db.Salas.Where(s => !s.Privada && s.Fase == Fase.Espera)
    .Select(s => new SalaResumenDto(s.Codigo, s.Nombre, s.Equipos, s.Participantes.Count, s.Categoria ?? "Todas")).ToListAsync());

// POST: crear una sala. Quien la crea es el anfitrión y entra automáticamente.
salas.MapPost("/", (CrearSalaDto d, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    if (string.IsNullOrWhiteSpace(d.Nombre) || d.Nombre.Length > 40) return Error(400, "Nombre de sala de 1 a 40 caracteres");
    if (d.NumPreguntas is not (5 or 10 or 15)) return Error(400, "El número de preguntas debe ser 5, 10 o 15");
    if (await EnAlgunaSala(db, Yo(u))) return Error(409, "Sal antes de tu sala actual");
    var sala = new Sala
    {
        // Código aleatorio de 8 caracteres a partir de un GUID.
        Codigo = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), Nombre = d.Nombre.Trim(), Privada = d.Privada, Equipos = d.Equipos,
        NumPreguntas = d.NumPreguntas, Categoria = string.IsNullOrWhiteSpace(d.Categoria) ? null : d.Categoria, AnfitrionId = Yo(u)
    };
    sala.Participantes.Add(new Participante { JugadorId = Yo(u) });
    db.Salas.Add(sala);
    await db.SaveChangesAsync();
    return Results.Created($"/api/salas/{sala.Codigo}", sala.Codigo);
}));

// GET: estado completo de la sala. El cliente lo pide cada 0,7 s (polling) para pintar la pantalla.
// Los rivales no ven tu respuesta ni tu voto hasta que se corrige la pregunta.
salas.MapGet("/{codigo}", async (string codigo, QuizDb db, ClaimsPrincipal u) =>
{
    var sala = await CargarSala(db, codigo, conChat: true);
    var mio = sala?.Participantes.SingleOrDefault(p => p.JugadorId == Yo(u));
    if (sala == null || mio == null) return Error(404, "No estás en esa sala");
    // Pregunta actual (solo mientras se juega o se ven los resultados).
    var p = sala.Fase is Fase.Pregunta or Fase.Resultados ? await db.Preguntas.FindAsync(sala.Ids[sala.Indice]) : null;
    bool revelar = sala.Fase is Fase.Resultados or Fase.Finalizada; // ¿se pueden enseñar las respuestas de todos?
    return Results.Ok(new EstadoSalaDto(sala.Codigo, sala.Nombre, sala.Equipos, sala.NumPreguntas, sala.Categoria, sala.AnfitrionId,
        sala.Fase.ToString(), sala.Fase == Fase.Espera ? 0 : Math.Min(sala.Indice + 1, sala.NumPreguntas),
        sala.FinFaseUtc is { } fin ? Math.Max(0, (fin - DateTime.UtcNow).TotalSeconds) : 0, // segundos que quedan
        p == null ? null : new PreguntaDto(p.Enunciado, p.Categoria, p.Dificultad, [p.OpcionA, p.OpcionB, p.OpcionC, p.OpcionD]),
        sala.Fase == Fase.Resultados ? p?.Correcta : null, // la correcta solo al corregir
        // Jugadores ordenados por puntos (ranking). La respuesta solo se ve si es la tuya, de tu equipo o ya se corrigió.
        sala.Participantes.OrderByDescending(j => j.Puntos).ThenBy(j => j.Jugador!.Nombre).Select(j => new JugadorDto(j.JugadorId,
            j.Jugador!.Nombre, j.Preparado, j.Equipo, j.Puntos, j.Aciertos, j.Racha,
            revelar || j == mio || (sala.Equipos && j.Equipo == mio.Equipo) ? j.Respuesta : null,
            j.Confirmada, j.PuntosRonda, j.AciertoRonda)).ToList(),
        sala.Mensajes.OrderBy(m => m.Id).TakeLast(40).Select(m => new MensajeDto(m.Nombre, m.Texto, m.FechaUtc)).ToList())); // últimos 40 mensajes
});

// POST: unirse a una sala (máximo 12 jugadores y solo si no hay partida en curso).
salas.MapPost("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, false, async (sala, mio) =>
    {
        if (mio != null) return Results.Ok(sala.Codigo); // ya estaba dentro
        if (sala.Fase is not (Fase.Espera or Fase.Finalizada)) return Error(409, "La partida ya ha empezado");
        if (sala.Participantes.Count >= 12) return Error(409, "La sala está llena (máximo 12)");
        if (await EnAlgunaSala(db, Yo(u))) return Error(409, "Sal antes de tu sala actual");
        sala.Participantes.Add(new Participante { JugadorId = Yo(u) });
        return Results.Ok(sala.Codigo);
    }));

// DELETE: salir de la sala. Si se queda vacía se borra; si salía el anfitrión, el siguiente pasa a serlo.
salas.MapDelete("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        sala.Participantes.Remove(mio!);
        db.Participantes.Remove(mio!);
        if (sala.Participantes.Count == 0) db.Salas.Remove(sala);
        else if (sala.AnfitrionId == mio!.JugadorId) sala.AnfitrionId = sala.Participantes[0].JugadorId; // nuevo anfitrión
        return Hecho(Results.NoContent());
    }));

// DELETE: expulsar (borrar) a otro jugador de la sala. Solo el anfitrión y fuera de partida.
salas.MapDelete("/{codigo}/jugadores/{jugadorId:int}", (string codigo, int jugadorId, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        var otro = sala.Participantes.SingleOrDefault(p => p.JugadorId == jugadorId);
        if (sala.AnfitrionId != mio!.JugadorId) return Hecho(Error(403, "Solo el anfitrión puede expulsar"));
        if (otro == null || otro == mio) return Hecho(Error(404, "Ese jugador no está en la sala"));
        if (sala.Fase is not (Fase.Espera or Fase.Finalizada)) return Hecho(Error(409, "No se puede expulsar durante la partida"));
        db.Participantes.Remove(otro);
        return Hecho(Results.NoContent());
    }));

// PUT: marcar / desmarcar "preparado" (alterna y devuelve el nuevo valor).
salas.MapPut("/{codigo}/preparado", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) => Hecho(Results.Ok(mio!.Preparado = !mio.Preparado))));

// POST: iniciar partida o revancha. Solo el anfitrión y con todos preparados.
salas.MapPost("/{codigo}/partida", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, async (sala, mio) =>
    {
        int n = sala.Participantes.Count, minimo = sala.Equipos ? 4 : 2;
        if (sala.AnfitrionId != mio!.JugadorId) return Error(403, "Solo el anfitrión puede iniciar");
        if (sala.Fase is not (Fase.Espera or Fase.Finalizada)) return Error(409, "La partida ya está en curso");
        if (n < minimo) return Error(409, $"Hacen falta al menos {minimo} jugadores");
        if (sala.Participantes.Any(p => !p.Preparado && p != mio)) return Error(409, "Faltan jugadores por prepararse");
        // Elige al azar las preguntas de la categoría (sin repetir) y guarda sus ids en la sala.
        var ids = await db.Preguntas.Where(p => sala.Categoria == null || p.Categoria == sala.Categoria).Select(p => p.Id).ToListAsync();
        if (ids.Count < sala.NumPreguntas) return Error(409, "No hay suficientes preguntas en esa categoría");
        sala.PreguntaIds = string.Join(',', ids.OrderBy(_ => Random.Shared.Next()).Take(sala.NumPreguntas));
        // Mezcla a los jugadores, reparte equipos y pone los marcadores a cero.
        var mezcla = sala.Participantes.OrderBy(_ => Random.Shared.Next()).ToList();
        for (int i = 0; i < n; i++) // equipos de 2 o 3: 7 jugadores = 3 + 2 + 2
        {
            mezcla[i].Equipo = sala.Equipos ? i % (n / 2) + 1 : 0;
            mezcla[i].Puntos = mezcla[i].Aciertos = mezcla[i].Racha = 0;
        }
        // Empieza la cuenta atrás; a partir de aquí el Supervisor mueve la partida solo.
        (sala.Indice, sala.Fase, sala.FinFaseUtc) = (0, Fase.CuentaAtras, DateTime.UtcNow.AddSeconds(Motor.SegundosCuentaAtras));
        return Results.NoContent();
    }));

// PUT: responder. En individual una sola vez; en equipos es un voto que se puede cambiar hasta confirmar.
salas.MapPut("/{codigo}/respuesta", (string codigo, TextoDto r, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        string opcion = r.Texto?.Trim().ToUpperInvariant() ?? "";
        if (opcion is not ("A" or "B" or "C" or "D")) return Hecho(Error(400, "Opción no válida"));
        if (!PreguntaAbierta(sala)) return Hecho(Error(409, "No hay ninguna pregunta abierta"));
        if (sala.Equipos ? mio!.Confirmada : mio!.Respuesta != null) return Hecho(Error(409, "Ya no puedes cambiar la respuesta"));
        (mio.Respuesta, mio.RespondidaUtc) = (opcion, DateTime.UtcNow); // la hora sirve para los puntos por velocidad
        return Hecho(Results.NoContent());
    }));

// POST: confirmar la respuesta del equipo. Solo si todos han votado lo mismo. Es definitiva.
salas.MapPost("/{codigo}/confirmacion", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        var equipo = sala.Participantes.Where(p => sala.Equipos && p.Equipo == mio!.Equipo).ToList();
        if (!PreguntaAbierta(sala) || equipo.Count == 0) return Hecho(Error(409, "No hay nada que confirmar"));
        if (equipo.Any(p => p.Respuesta == null || p.Respuesta != mio!.Respuesta)) return Hecho(Error(409, "Falta unanimidad en el equipo"));
        equipo.ForEach(p => p.Confirmada = true);
        return Hecho(Results.NoContent());
    }));

// POST: enviar un mensaje al chat de la sala.
salas.MapPost("/{codigo}/chat", (string codigo, TextoDto m, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        string texto = m.Texto?.Trim() ?? "";
        if (texto.Length is < 1 or > 200) return Hecho(Error(400, "El mensaje debe tener de 1 a 200 caracteres"));
        sala.Mensajes.Add(new Mensaje { Nombre = u.Identity!.Name!, Texto = texto, FechaUtc = DateTime.UtcNow });
        return Hecho(Results.Created($"/api/salas/{codigo}", texto));
    }));

app.Run(); // arranca el servidor y se queda escuchando peticiones

// ---------- Utilidades ----------
// Id del jugador que hace la petición (sale de la cookie de sesión).
static int Yo(ClaimsPrincipal u) => int.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);
// Respuesta de error en JSON con su código HTTP: { "mensaje": "..." }.
static IResult Error(int estado, string mensaje) => Results.Json(new { mensaje }, statusCode: estado);
// ¿El jugador ya está en alguna sala? (solo se puede estar en una a la vez).
static Task<bool> EnAlgunaSala(QuizDb db, int yo) => db.Participantes.AnyAsync(p => p.JugadorId == yo);
// Envuelve un resultado en una Task para las acciones que no necesitan await.
static Task<IResult> Hecho(IResult resultado) => Task.FromResult(resultado);
// ¿Se puede responder ahora mismo?
static bool PreguntaAbierta(Sala s) => s.Fase == Fase.Pregunta && DateTime.UtcNow < s.FinFaseUtc;

// Carga una sala por su código con sus participantes (y el chat si se pide).
static Task<Sala?> CargarSala(QuizDb db, string codigo, bool conChat = false)
{
    IQueryable<Sala> consulta = db.Salas.Include(s => s.Participantes).ThenInclude(p => p.Jugador);
    return (conChat ? consulta.Include(s => s.Mensajes) : consulta).SingleOrDefaultAsync(s => s.Codigo == codigo.Trim().ToUpper());
}

// GESTIÓN DEL RECURSO COMPARTIDO: ejecuta una operación con el semáforo tomado,
// así solo hay una escritura a la vez en la base de datos (evita condiciones de carrera).
static async Task<IResult> Bloqueado(SemaphoreSlim bloqueo, Func<Task<IResult>> accion)
{
    await bloqueo.WaitAsync(); // espera su turno de forma asíncrona
    try { return await accion(); }
    finally { bloqueo.Release(); } // siempre se libera, aunque haya error
}

// Carga la sala y al jugador, ejecuta la acción y guarda los cambios, todo con el semáforo tomado.
// soloMiembros = true -> si no estás en la sala devuelve 404.
static Task<IResult> ConSala(QuizDb db, string codigo, SemaphoreSlim bloqueo, ClaimsPrincipal u, bool soloMiembros,
    Func<Sala, Participante?, Task<IResult>> accion) => Bloqueado(bloqueo, async () =>
{
    var sala = await CargarSala(db, codigo);
    var mio = sala?.Participantes.SingleOrDefault(p => p.JugadorId == Yo(u));
    if (sala == null || (soloMiembros && mio == null)) return Error(404, "No estás en esa sala");
    var resultado = await accion(sala, mio);
    await db.SaveChangesAsync();
    return resultado;
});

using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QuizArena.Contratos;
using QuizArena.Servidor;

// Servidor REST de Quiz Arena (ASP.NET Core, Minimal API).

const int MaxJugadoresSala = 12;
const int MaxMensajesChat = 40;

// ===================== 1. Configuración de servicios =====================
var builder = WebApplication.CreateBuilder(args);

string rutaBaseDatos = Path.Combine(builder.Environment.ContentRootPath, "quizarena.db");
builder.Services.AddDbContext<QuizDb>(o => o.UseSqlite($"Data Source={rutaBaseDatos}"));

// Recurso compartido: un único semáforo, una escritura a la vez.
builder.Services.AddSingleton(new SemaphoreSlim(1, 1));

builder.Services.AddHostedService<Supervisor>(); // avanza las partidas (Motor.cs)
builder.Services.AddOpenApi();

// Sesión con cookie. Sin sesión se responde 401/403 en vez de redirigir a un login.
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(opciones =>
{
    opciones.Events.OnRedirectToLogin = contexto =>
    {
        contexto.Response.StatusCode = 401;
        return Task.CompletedTask;
    };
    opciones.Events.OnRedirectToAccessDenied = contexto =>
    {
        contexto.Response.StatusCode = 403;
        return Task.CompletedTask;
    };
});

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// ===================== 2. Base de datos y Swagger =====================
await PrepararBaseDeDatosAsync(app);

const string PaginaSwagger = """
    <!DOCTYPE html><html><head><meta charset="utf-8"><title>Quiz Arena API</title>
    <link rel="stylesheet" href="https://unpkg.com/swagger-ui-dist@5/swagger-ui.css"></head>
    <body><div id="ui"></div><script src="https://unpkg.com/swagger-ui-dist@5/swagger-ui-bundle.js"></script>
    <script>SwaggerUIBundle({ url: '/openapi/v1.json', dom_id: '#ui' });</script></body></html>
    """;
app.MapOpenApi();
app.MapGet("/swagger", () => Results.Content(PaginaSwagger, "text/html")).ExcludeFromDescription();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();

var hasher = new PasswordHasher<Jugador>();

// ===================== 3. Endpoints de acceso =====================

// POST /api/acceso/registrar: crea un usuario. 201 · 400 · 409 nombre repetido
app.MapPost("/api/acceso/registrar", (Credenciales datos, QuizDb db, SemaphoreSlim bloqueo) =>
    Bloqueado(bloqueo, async () =>
    {
        string nombre = datos.Nombre?.Trim() ?? "";
        bool nombreValido = nombre.Length is >= 3 and <= 20;
        if (!nombreValido || !ClaveValida(datos.Clave))
            return Error(400, "Nombre de 3 a 20 caracteres y contraseña de 6 a 64");
        if (await db.Jugadores.AnyAsync(j => j.Nombre == nombre))
            return Error(409, "Ese nombre ya existe");

        var jugador = new Jugador { Nombre = nombre };
        jugador.Clave = hasher.HashPassword(jugador, datos.Clave); // se guarda el hash
        db.Jugadores.Add(jugador);
        await db.SaveChangesAsync();
        return Results.Created($"/api/jugadores/{jugador.Id}", new SesionDto(jugador.Id, jugador.Nombre));
    }));

// POST /api/acceso/sesion: inicia sesión y crea la cookie. 200 · 401
app.MapPost("/api/acceso/sesion", async (Credenciales datos, QuizDb db, HttpContext http) =>
{
    string nombre = (datos.Nombre ?? "").Trim();
    var jugador = await db.Jugadores.SingleOrDefaultAsync(j => j.Nombre == nombre);
    if (jugador == null || !ClaveCorrecta(jugador, datos.Clave))
        return Error(401, "Nombre o contraseña incorrectos");

    Claim[] datosCookie =
    [
        new Claim(ClaimTypes.NameIdentifier, jugador.Id.ToString()),
        new Claim(ClaimTypes.Name, jugador.Nombre)
    ];
    var identidad = new ClaimsIdentity(datosCookie, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(new ClaimsPrincipal(identidad));
    return Results.Ok(new SesionDto(jugador.Id, jugador.Nombre));
});

// DELETE /api/acceso/sesion: cierra la sesión. 204
app.MapDelete("/api/acceso/sesion", async (HttpContext http) =>
{
    await http.SignOutAsync();
    return Results.NoContent();
});

// PUT /api/acceso/clave: cambia la contraseña. 204 · 401 · 400
app.MapPut("/api/acceso/clave", (CambioClaveDto datos, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    Bloqueado(bloqueo, async () =>
    {
        var jugador = await db.Jugadores.FindAsync(Yo(usuario));
        if (jugador == null || !ClaveCorrecta(jugador, datos.ClaveActual))
            return Error(401, "La contraseña actual no es correcta");
        if (!ClaveValida(datos.ClaveNueva))
            return Error(400, "La contraseña nueva debe tener de 6 a 64 caracteres");

        jugador.Clave = hasher.HashPassword(jugador, datos.ClaveNueva);
        await db.SaveChangesAsync();
        return Results.NoContent();
    }))
    .RequireAuthorization();

// DELETE /api/acceso/cuenta: borra la propia cuenta. 204 · 404 · 409 sigues en una sala
app.MapDelete("/api/acceso/cuenta", (QuizDb db, HttpContext http, SemaphoreSlim bloqueo) =>
    Bloqueado(bloqueo, async () =>
    {
        var jugador = await db.Jugadores.FindAsync(Yo(http.User));
        if (jugador == null)
            return Error(404, "La cuenta no existe");
        if (await EnAlgunaSala(db, jugador.Id))
            return Error(409, "Sal antes de tu sala actual");

        db.Jugadores.Remove(jugador);
        await db.SaveChangesAsync();
        await http.SignOutAsync();
        return Results.NoContent();
    }))
    .RequireAuthorization();

// GET /api/categorias: categorías de las preguntas. 200
app.MapGet("/api/categorias", async (QuizDb db) =>
    await db.Preguntas.Select(p => p.Categoria).Distinct().OrderBy(c => c).ToListAsync());

// ===================== 4. Endpoints de salas (exigen sesión) =====================
var salas = app.MapGroup("/api/salas").RequireAuthorization();

// GET /api/salas: salas públicas en espera. 200
salas.MapGet("/", async (QuizDb db) =>
    await db.Salas
        .Where(s => !s.Privada && s.Fase == Fase.Espera)
        .Select(s => new SalaResumenDto(s.Codigo, s.Nombre, s.Equipos, s.Participantes.Count, s.Categoria ?? "Todas"))
        .ToListAsync());

// POST /api/salas: crea una sala; el creador es el anfitrión. 201 · 400 · 409
salas.MapPost("/", (CrearSalaDto datos, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    Bloqueado(bloqueo, async () =>
    {
        if (string.IsNullOrWhiteSpace(datos.Nombre) || datos.Nombre.Length > 40)
            return Error(400, "Nombre de sala de 1 a 40 caracteres");
        if (datos.NumPreguntas is not (5 or 10 or 15))
            return Error(400, "El número de preguntas debe ser 5, 10 o 15");
        if (await EnAlgunaSala(db, Yo(usuario)))
            return Error(409, "Sal antes de tu sala actual");

        var sala = new Sala
        {
            Codigo = NuevoCodigo(),
            Nombre = datos.Nombre.Trim(),
            Privada = datos.Privada,
            Equipos = datos.Equipos,
            NumPreguntas = datos.NumPreguntas,
            Categoria = string.IsNullOrWhiteSpace(datos.Categoria) ? null : datos.Categoria,
            AnfitrionId = Yo(usuario)
        };
        sala.Participantes.Add(new Participante { JugadorId = Yo(usuario) });
        db.Salas.Add(sala);
        await db.SaveChangesAsync();
        return Results.Created($"/api/salas/{sala.Codigo}", sala.Codigo);
    }));

// GET /api/salas/{codigo}: estado de la sala (polling cada 0,7 s). 200 · 404
salas.MapGet("/{codigo}", async (string codigo, QuizDb db, ClaimsPrincipal usuario) =>
{
    var sala = await CargarSala(db, codigo, conChat: true);
    var mio = sala?.Participantes.SingleOrDefault(p => p.JugadorId == Yo(usuario));
    if (sala == null || mio == null)
        return Error(404, "No estás en esa sala");

    bool hayPregunta = sala.Fase is Fase.Pregunta or Fase.Resultados;
    var pregunta = hayPregunta ? await db.Preguntas.FindAsync(sala.Ids[sala.Indice]) : null;
    return Results.Ok(ConstruirEstado(sala, mio, pregunta));
});

// POST /api/salas/{codigo}/jugadores: unirse. 200 · 404 · 409 empezada, llena o ya en otra sala
salas.MapPost("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: false, async (sala, mio) =>
    {
        if (mio != null)
            return Results.Ok(sala.Codigo); // ya estaba dentro
        if (!SinPartida(sala))
            return Error(409, "La partida ya ha empezado");
        if (sala.Participantes.Count >= MaxJugadoresSala)
            return Error(409, "La sala está llena (máximo 12)");
        if (await EnAlgunaSala(db, Yo(usuario)))
            return Error(409, "Sal antes de tu sala actual");

        sala.Participantes.Add(new Participante { JugadorId = Yo(usuario) });
        return Results.Ok(sala.Codigo);
    }));

// DELETE /api/salas/{codigo}/jugadores: salir de la sala. 204 · 404
salas.MapDelete("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        var yo = mio!;
        sala.Participantes.Remove(yo);
        db.Participantes.Remove(yo);

        if (sala.Participantes.Count == 0)
            db.Salas.Remove(sala);                              // vacía: se borra
        else if (sala.AnfitrionId == yo.JugadorId)
            sala.AnfitrionId = sala.Participantes[0].JugadorId; // nuevo anfitrión
        return Hecho(Results.NoContent());
    }));

// DELETE /api/salas/{codigo}/jugadores/{jugadorId}: el anfitrión expulsa a otro. 204 · 403 · 404 · 409
salas.MapDelete("/{codigo}/jugadores/{jugadorId:int}",
    (string codigo, int jugadorId, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        var otro = sala.Participantes.SingleOrDefault(p => p.JugadorId == jugadorId);
        if (sala.AnfitrionId != mio!.JugadorId)
            return Hecho(Error(403, "Solo el anfitrión puede expulsar"));
        if (otro == null || otro == mio)
            return Hecho(Error(404, "Ese jugador no está en la sala"));
        if (!SinPartida(sala))
            return Hecho(Error(409, "No se puede expulsar durante la partida"));

        db.Participantes.Remove(otro);
        return Hecho(Results.NoContent());
    }));

// PUT /api/salas/{codigo}/preparado: alterna "preparado". 200 · 404
salas.MapPut("/{codigo}/preparado", (string codigo, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        var yo = mio!;
        yo.Preparado = !yo.Preparado;
        return Hecho(Results.Ok(yo.Preparado));
    }));

// POST /api/salas/{codigo}/partida: inicia la partida (solo el anfitrión). 204 · 403 · 409
salas.MapPost("/{codigo}/partida", (string codigo, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, async (sala, mio) =>
    {
        int minimo = sala.Equipos ? 4 : 2;
        if (sala.AnfitrionId != mio!.JugadorId)
            return Error(403, "Solo el anfitrión puede iniciar");
        if (!SinPartida(sala))
            return Error(409, "La partida ya está en curso");
        if (sala.Participantes.Count < minimo)
            return Error(409, $"Hacen falta al menos {minimo} jugadores");
        if (sala.Participantes.Any(p => !p.Preparado && p != mio))
            return Error(409, "Faltan jugadores por prepararse");

        // Preguntas al azar de la categoría, sin repetir.
        var ids = await db.Preguntas
            .Where(p => sala.Categoria == null || p.Categoria == sala.Categoria)
            .Select(p => p.Id)
            .ToListAsync();
        if (ids.Count < sala.NumPreguntas)
            return Error(409, "No hay suficientes preguntas en esa categoría");
        sala.PreguntaIds = string.Join(',', ids.OrderBy(_ => Random.Shared.Next()).Take(sala.NumPreguntas));

        RepartirEquipos(sala);

        // Cuenta atrás; desde aquí el Supervisor mueve la partida.
        sala.Indice = 0;
        sala.Fase = Fase.CuentaAtras;
        sala.FinFaseUtc = DateTime.UtcNow.AddSeconds(Motor.SegundosCuentaAtras);
        return Results.NoContent();
    }));

// PUT /api/salas/{codigo}/respuesta: responde A-D (en equipos, voto cambiable). 204 · 400 · 409
salas.MapPut("/{codigo}/respuesta", (string codigo, TextoDto datos, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        var yo = mio!;
        string opcion = datos.Texto?.Trim().ToUpperInvariant() ?? "";
        bool yaNoPuedeCambiar = sala.Equipos ? yo.Confirmada : yo.Respuesta != null;
        if (opcion is not ("A" or "B" or "C" or "D"))
            return Hecho(Error(400, "Opción no válida"));
        if (!PreguntaAbierta(sala))
            return Hecho(Error(409, "No hay ninguna pregunta abierta"));
        if (yaNoPuedeCambiar)
            return Hecho(Error(409, "Ya no puedes cambiar la respuesta"));

        yo.Respuesta = opcion;
        yo.RespondidaUtc = DateTime.UtcNow; // para los puntos por velocidad
        return Hecho(Results.NoContent());
    }));

// POST /api/salas/{codigo}/confirmacion: confirma el voto del equipo (unanimidad). 204 · 409
salas.MapPost("/{codigo}/confirmacion", (string codigo, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        var yo = mio!;
        var miEquipo = sala.Participantes.Where(p => sala.Equipos && p.Equipo == yo.Equipo).ToList();
        bool unanimidad = miEquipo.All(p => p.Respuesta != null && p.Respuesta == yo.Respuesta);
        if (!PreguntaAbierta(sala) || miEquipo.Count == 0)
            return Hecho(Error(409, "No hay nada que confirmar"));
        if (!unanimidad)
            return Hecho(Error(409, "Falta unanimidad en el equipo"));

        miEquipo.ForEach(p => p.Confirmada = true);
        return Hecho(Results.NoContent());
    }));

// POST /api/salas/{codigo}/chat: envía un mensaje. 201 · 400
salas.MapPost("/{codigo}/chat", (string codigo, TextoDto datos, QuizDb db, ClaimsPrincipal usuario, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, usuario, soloMiembros: true, (sala, mio) =>
    {
        string texto = datos.Texto?.Trim() ?? "";
        if (texto.Length is < 1 or > 200)
            return Hecho(Error(400, "El mensaje debe tener de 1 a 200 caracteres"));

        sala.Mensajes.Add(new Mensaje { Nombre = usuario.Identity!.Name!, Texto = texto, FechaUtc = DateTime.UtcNow });
        return Hecho(Results.Created($"/api/salas/{codigo}", texto));
    }));

app.Run();

// ===================== 5. Recurso compartido: el semáforo =====================

// Ejecuta la acción con el semáforo tomado: solo una escritura a la vez.
static async Task<IResult> Bloqueado(SemaphoreSlim bloqueo, Func<Task<IResult>> accion)
{
    await bloqueo.WaitAsync();
    try
    {
        return await accion();
    }
    finally
    {
        bloqueo.Release(); // siempre se libera, aunque haya error
    }
}

// Carga la sala, ejecuta la acción y guarda, con el semáforo tomado. soloMiembros: 404 si no estás dentro.
static Task<IResult> ConSala(QuizDb db, string codigo, SemaphoreSlim bloqueo, ClaimsPrincipal usuario,
    bool soloMiembros, Func<Sala, Participante?, Task<IResult>> accion) =>
    Bloqueado(bloqueo, async () =>
    {
        var sala = await CargarSala(db, codigo);
        var mio = sala?.Participantes.SingleOrDefault(p => p.JugadorId == Yo(usuario));
        if (sala == null || (soloMiembros && mio == null))
            return Error(404, "No estás en esa sala");

        var resultado = await accion(sala, mio);
        await db.SaveChangesAsync();
        return resultado;
    });

// ===================== 6. Utilidades =====================

static Task<Sala?> CargarSala(QuizDb db, string codigo, bool conChat = false)
{
    IQueryable<Sala> consulta = db.Salas.Include(s => s.Participantes).ThenInclude(p => p.Jugador);
    if (conChat)
        consulta = consulta.Include(s => s.Mensajes);
    string codigoBuscado = codigo.Trim().ToUpper();
    return consulta.SingleOrDefaultAsync(s => s.Codigo == codigoBuscado);
}

static string NuevoCodigo() => Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();

static Task<bool> EnAlgunaSala(QuizDb db, int jugadorId) => db.Participantes.AnyAsync(p => p.JugadorId == jugadorId);

static bool SinPartida(Sala sala) => sala.Fase is Fase.Espera or Fase.Finalizada;

static bool PreguntaAbierta(Sala sala) => sala.Fase == Fase.Pregunta && DateTime.UtcNow < sala.FinFaseUtc;

// Mezcla a los jugadores, hace equipos de 2 o 3 y pone los marcadores a cero.
static void RepartirEquipos(Sala sala)
{
    var mezcla = sala.Participantes.OrderBy(_ => Random.Shared.Next()).ToList();
    int numEquipos = mezcla.Count / 2;
    for (int i = 0; i < mezcla.Count; i++)
    {
        mezcla[i].Equipo = sala.Equipos ? i % numEquipos + 1 : 0;
        mezcla[i].Puntos = mezcla[i].Aciertos = mezcla[i].Racha = 0;
    }
}

// Lo que ve un jugador: la correcta solo al corregir y las respuestas ajenas solo de su equipo.
static EstadoSalaDto ConstruirEstado(Sala sala, Participante mio, Pregunta? pregunta)
{
    int numeroPregunta = sala.Fase == Fase.Espera ? 0 : Math.Min(sala.Indice + 1, sala.NumPreguntas);
    double segundosRestantes = sala.FinFaseUtc is { } fin ? Math.Max(0, (fin - DateTime.UtcNow).TotalSeconds) : 0;
    bool revelar = sala.Fase is Fase.Resultados or Fase.Finalizada;

    PreguntaDto? preguntaDto = pregunta == null ? null : new PreguntaDto(pregunta.Enunciado, pregunta.Categoria,
        pregunta.Dificultad, [pregunta.OpcionA, pregunta.OpcionB, pregunta.OpcionC, pregunta.OpcionD]);
    string? correcta = sala.Fase == Fase.Resultados ? pregunta?.Correcta : null;

    var jugadores = sala.Participantes
        .OrderByDescending(p => p.Puntos)
        .ThenBy(p => p.Jugador!.Nombre)
        .Select(p =>
        {
            bool puedoVerla = revelar || p == mio || (sala.Equipos && p.Equipo == mio.Equipo);
            return new JugadorDto(p.JugadorId, p.Jugador!.Nombre, p.Preparado, p.Equipo, p.Puntos, p.Aciertos,
                p.Racha, puedoVerla ? p.Respuesta : null, p.Confirmada, p.PuntosRonda, p.AciertoRonda);
        })
        .ToList();

    var chat = sala.Mensajes
        .OrderBy(m => m.Id)
        .TakeLast(MaxMensajesChat)
        .Select(m => new MensajeDto(m.Nombre, m.Texto, m.FechaUtc))
        .ToList();

    return new EstadoSalaDto(sala.Codigo, sala.Nombre, sala.Equipos, sala.NumPreguntas, sala.Categoria,
        sala.AnfitrionId, sala.Fase.ToString(), numeroPregunta, segundosRestantes, preguntaDto, correcta,
        jugadores, chat);
}

// Id del jugador, sacado de la cookie.
static int Yo(ClaimsPrincipal usuario) => int.Parse(usuario.FindFirstValue(ClaimTypes.NameIdentifier)!);

static bool ClaveValida(string? clave) => clave is { Length: >= 6 and <= 64 };

bool ClaveCorrecta(Jugador jugador, string? clave) =>
    hasher.VerifyHashedPassword(jugador, jugador.Clave, clave ?? "") != PasswordVerificationResult.Failed;

// Error en JSON: { "mensaje": "..." }.
static IResult Error(int estado, string mensaje) => Results.Json(new { mensaje }, statusCode: estado);

static Task<IResult> Hecho(IResult resultado) => Task.FromResult(resultado);

// Crea las tablas y, la primera vez, carga Datos/preguntas.json.
static async Task PrepararBaseDeDatosAsync(WebApplication app)
{
    using var ambito = app.Services.CreateScope();
    var db = ambito.ServiceProvider.GetRequiredService<QuizDb>();
    await db.Database.EnsureCreatedAsync();
    if (await db.Preguntas.AnyAsync())
        return;

    string ruta = Path.Combine(AppContext.BaseDirectory, "Datos", "preguntas.json");
    await using var json = File.OpenRead(ruta);
    var preguntas = await JsonSerializer.DeserializeAsync<List<Pregunta>>(json, JsonSerializerOptions.Web);
    db.Preguntas.AddRange(preguntas!);
    await db.SaveChangesAsync();
}

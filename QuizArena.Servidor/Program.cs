using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QuizArena.Contratos;
using QuizArena.Servidor;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDbContext<QuizDb>(o => o.UseSqlite($"Data Source={Path.Combine(builder.Environment.ContentRootPath, "quizarena.db")}"));
builder.Services.AddSingleton(new SemaphoreSlim(1, 1)); // protege la base de datos compartida
builder.Services.AddHostedService<Supervisor>();
builder.Services.AddOpenApi();
builder.Services.AddAuthorization();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// Crear la base de datos y cargar las 112 preguntas la primera vez.
using (var ambito = app.Services.CreateScope())
{
    var db = ambito.ServiceProvider.GetRequiredService<QuizDb>();
    await db.Database.EnsureCreatedAsync();
    if (!await db.Preguntas.AnyAsync())
    {
        await using var json = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Datos", "preguntas.json"));
        db.Preguntas.AddRange((await JsonSerializer.DeserializeAsync<List<Pregunta>>(json, JsonSerializerOptions.Web))!);
        await db.SaveChangesAsync();
    }
}

// Swagger: documento OpenAPI y página para probar la API desde el navegador.
app.MapOpenApi();
app.MapGet("/swagger", () => Results.Content("""
    <!DOCTYPE html><html><head><meta charset="utf-8"><title>Quiz Arena API</title>
    <link rel="stylesheet" href="https://unpkg.com/swagger-ui-dist@5/swagger-ui.css"></head>
    <body><div id="ui"></div><script src="https://unpkg.com/swagger-ui-dist@5/swagger-ui-bundle.js"></script>
    <script>SwaggerUIBundle({ url: '/openapi/v1.json', dom_id: '#ui' });</script></body></html>
    """, "text/html")).ExcludeFromDescription();
app.MapGet("/", () => Results.Redirect("/swagger")).ExcludeFromDescription();
var hasher = new PasswordHasher<Jugador>();

// ---------- Acceso ----------
app.MapPost("/api/acceso/registrar", (Credenciales c, QuizDb db, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    string nombre = c.Nombre?.Trim() ?? "";
    if (nombre.Length is < 3 or > 20 || c.Clave is not { Length: >= 6 and <= 64 })
        return Error(400, "Nombre de 3 a 20 caracteres y contraseña de 6 a 64");
    if (await db.Jugadores.AnyAsync(j => j.Nombre == nombre)) return Error(409, "Ese nombre ya existe");
    var jugador = new Jugador { Nombre = nombre };
    jugador.Clave = hasher.HashPassword(jugador, c.Clave);
    db.Jugadores.Add(jugador);
    await db.SaveChangesAsync();
    return Results.Created($"/api/jugadores/{jugador.Id}", new SesionDto(jugador.Id, jugador.Nombre));
}));

app.MapPost("/api/acceso/sesion", async (Credenciales c, QuizDb db, HttpContext http) =>
{
    var j = await db.Jugadores.SingleOrDefaultAsync(j => j.Nombre == (c.Nombre ?? "").Trim());
    if (j == null || hasher.VerifyHashedPassword(j, j.Clave, c.Clave ?? "") == PasswordVerificationResult.Failed)
        return Error(401, "Nombre o contraseña incorrectos");
    await http.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, j.Id.ToString()),
        new Claim(ClaimTypes.Name, j.Nombre)], CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(new SesionDto(j.Id, j.Nombre));
});

app.MapDelete("/api/acceso/sesion", async (HttpContext http) => { await http.SignOutAsync(); return Results.NoContent(); });

app.MapGet("/api/categorias", async (QuizDb db) => await db.Preguntas.Select(p => p.Categoria).Distinct().OrderBy(c => c).ToListAsync());

// ---------- Salas (requieren sesión) ----------
var salas = app.MapGroup("/api/salas").RequireAuthorization();

salas.MapGet("/", async (QuizDb db) => await db.Salas.Where(s => !s.Privada && s.Fase == Fase.Espera)
    .Select(s => new SalaResumenDto(s.Codigo, s.Nombre, s.Equipos, s.Participantes.Count, s.Categoria ?? "Todas")).ToListAsync());

salas.MapPost("/", (CrearSalaDto d, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) => Bloqueado(bloqueo, async () =>
{
    if (string.IsNullOrWhiteSpace(d.Nombre) || d.Nombre.Length > 40) return Error(400, "Nombre de sala de 1 a 40 caracteres");
    if (d.NumPreguntas is not (5 or 10 or 15)) return Error(400, "El número de preguntas debe ser 5, 10 o 15");
    if (await EnAlgunaSala(db, Yo(u))) return Error(409, "Sal antes de tu sala actual");
    var sala = new Sala
    {
        Codigo = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), Nombre = d.Nombre.Trim(), Privada = d.Privada, Equipos = d.Equipos,
        NumPreguntas = d.NumPreguntas, Categoria = string.IsNullOrWhiteSpace(d.Categoria) ? null : d.Categoria, AnfitrionId = Yo(u)
    };
    sala.Participantes.Add(new Participante { JugadorId = Yo(u) });
    db.Salas.Add(sala);
    await db.SaveChangesAsync();
    return Results.Created($"/api/salas/{sala.Codigo}", sala.Codigo);
}));

// Estado completo: los rivales no ven tu respuesta ni tu voto hasta que se corrige la pregunta.
salas.MapGet("/{codigo}", async (string codigo, QuizDb db, ClaimsPrincipal u) =>
{
    var sala = await CargarSala(db, codigo, conChat: true);
    var mio = sala?.Participantes.SingleOrDefault(p => p.JugadorId == Yo(u));
    if (sala == null || mio == null) return Error(404, "No estás en esa sala");
    var p = sala.Fase is Fase.Pregunta or Fase.Resultados ? await db.Preguntas.FindAsync(sala.Ids[sala.Indice]) : null;
    bool revelar = sala.Fase is Fase.Resultados or Fase.Finalizada;
    return Results.Ok(new EstadoSalaDto(sala.Codigo, sala.Nombre, sala.Equipos, sala.NumPreguntas, sala.Categoria, sala.AnfitrionId,
        sala.Fase.ToString(), sala.Fase == Fase.Espera ? 0 : Math.Min(sala.Indice + 1, sala.NumPreguntas),
        sala.FinFaseUtc is { } fin ? Math.Max(0, (fin - DateTime.UtcNow).TotalSeconds) : 0,
        p == null ? null : new PreguntaDto(p.Enunciado, p.Categoria, p.Dificultad, [p.OpcionA, p.OpcionB, p.OpcionC, p.OpcionD]),
        sala.Fase == Fase.Resultados ? p?.Correcta : null,
        sala.Participantes.OrderByDescending(j => j.Puntos).ThenBy(j => j.Jugador!.Nombre).Select(j => new JugadorDto(j.JugadorId,
            j.Jugador!.Nombre, j.Preparado, j.Equipo, j.Puntos, j.Aciertos, j.Racha,
            revelar || j == mio || (sala.Equipos && j.Equipo == mio.Equipo) ? j.Respuesta : null,
            j.Confirmada, j.PuntosRonda, j.AciertoRonda)).ToList(),
        sala.Mensajes.OrderBy(m => m.Id).TakeLast(40).Select(m => new MensajeDto(m.Nombre, m.Texto, m.FechaUtc)).ToList()));
});

// Unirse (POST) y salir (DELETE) de una sala.
salas.MapPost("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, false, async (sala, mio) =>
    {
        if (mio != null) return Results.Ok(sala.Codigo);
        if (sala.Fase is not (Fase.Espera or Fase.Finalizada)) return Error(409, "La partida ya ha empezado");
        if (sala.Participantes.Count >= 12) return Error(409, "La sala está llena (máximo 12)");
        if (await EnAlgunaSala(db, Yo(u))) return Error(409, "Sal antes de tu sala actual");
        sala.Participantes.Add(new Participante { JugadorId = Yo(u) });
        return Results.Ok(sala.Codigo);
    }));

salas.MapDelete("/{codigo}/jugadores", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        sala.Participantes.Remove(mio!);
        db.Participantes.Remove(mio!);
        if (sala.Participantes.Count == 0) db.Salas.Remove(sala);
        else if (sala.AnfitrionId == mio!.JugadorId) sala.AnfitrionId = sala.Participantes[0].JugadorId; // nuevo anfitrión
        return Hecho(Results.NoContent());
    }));

salas.MapPut("/{codigo}/preparado", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) => Hecho(Results.Ok(mio!.Preparado = !mio.Preparado))));

// Iniciar partida o revancha: solo el anfitrión y con todos preparados.
salas.MapPost("/{codigo}/partida", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, async (sala, mio) =>
    {
        int n = sala.Participantes.Count, minimo = sala.Equipos ? 4 : 2;
        if (sala.AnfitrionId != mio!.JugadorId) return Error(403, "Solo el anfitrión puede iniciar");
        if (sala.Fase is not (Fase.Espera or Fase.Finalizada)) return Error(409, "La partida ya está en curso");
        if (n < minimo) return Error(409, $"Hacen falta al menos {minimo} jugadores");
        if (sala.Participantes.Any(p => !p.Preparado && p != mio)) return Error(409, "Faltan jugadores por prepararse");
        var ids = await db.Preguntas.Where(p => sala.Categoria == null || p.Categoria == sala.Categoria).Select(p => p.Id).ToListAsync();
        if (ids.Count < sala.NumPreguntas) return Error(409, "No hay suficientes preguntas en esa categoría");
        sala.PreguntaIds = string.Join(',', ids.OrderBy(_ => Random.Shared.Next()).Take(sala.NumPreguntas));
        var mezcla = sala.Participantes.OrderBy(_ => Random.Shared.Next()).ToList();
        for (int i = 0; i < n; i++) // equipos de 2 o 3: 7 jugadores = 3 + 2 + 2
        {
            mezcla[i].Equipo = sala.Equipos ? i % (n / 2) + 1 : 0;
            mezcla[i].Puntos = mezcla[i].Aciertos = mezcla[i].Racha = 0;
        }
        (sala.Indice, sala.Fase, sala.FinFaseUtc) = (0, Fase.CuentaAtras, DateTime.UtcNow.AddSeconds(Motor.SegundosCuentaAtras));
        return Results.NoContent();
    }));

// Responder (PUT): en individual una sola vez; en equipos es un voto que se puede cambiar hasta confirmar.
salas.MapPut("/{codigo}/respuesta", (string codigo, TextoDto r, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        string opcion = r.Texto?.Trim().ToUpperInvariant() ?? "";
        if (opcion is not ("A" or "B" or "C" or "D")) return Hecho(Error(400, "Opción no válida"));
        if (!PreguntaAbierta(sala)) return Hecho(Error(409, "No hay ninguna pregunta abierta"));
        if (sala.Equipos ? mio!.Confirmada : mio!.Respuesta != null) return Hecho(Error(409, "Ya no puedes cambiar la respuesta"));
        (mio.Respuesta, mio.RespondidaUtc) = (opcion, DateTime.UtcNow);
        return Hecho(Results.NoContent());
    }));

// Confirmar la respuesta del equipo: solo si todos han votado lo mismo. Es definitiva.
salas.MapPost("/{codigo}/confirmacion", (string codigo, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        var equipo = sala.Participantes.Where(p => sala.Equipos && p.Equipo == mio!.Equipo).ToList();
        if (!PreguntaAbierta(sala) || equipo.Count == 0) return Hecho(Error(409, "No hay nada que confirmar"));
        if (equipo.Any(p => p.Respuesta == null || p.Respuesta != mio!.Respuesta)) return Hecho(Error(409, "Falta unanimidad en el equipo"));
        equipo.ForEach(p => p.Confirmada = true);
        return Hecho(Results.NoContent());
    }));

salas.MapPost("/{codigo}/chat", (string codigo, TextoDto m, QuizDb db, ClaimsPrincipal u, SemaphoreSlim bloqueo) =>
    ConSala(db, codigo, bloqueo, u, true, (sala, mio) =>
    {
        string texto = m.Texto?.Trim() ?? "";
        if (texto.Length is < 1 or > 200) return Hecho(Error(400, "El mensaje debe tener de 1 a 200 caracteres"));
        sala.Mensajes.Add(new Mensaje { Nombre = u.Identity!.Name!, Texto = texto, FechaUtc = DateTime.UtcNow });
        return Hecho(Results.Created($"/api/salas/{codigo}", texto));
    }));

app.Run();

// ---------- Utilidades ----------
static int Yo(ClaimsPrincipal u) => int.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!);
static IResult Error(int estado, string mensaje) => Results.Json(new { mensaje }, statusCode: estado);
static Task<bool> EnAlgunaSala(QuizDb db, int yo) => db.Participantes.AnyAsync(p => p.JugadorId == yo);
static Task<IResult> Hecho(IResult resultado) => Task.FromResult(resultado);
static bool PreguntaAbierta(Sala s) => s.Fase == Fase.Pregunta && DateTime.UtcNow < s.FinFaseUtc;

static Task<Sala?> CargarSala(QuizDb db, string codigo, bool conChat = false)
{
    IQueryable<Sala> consulta = db.Salas.Include(s => s.Participantes).ThenInclude(p => p.Jugador);
    return (conChat ? consulta.Include(s => s.Mensajes) : consulta).SingleOrDefaultAsync(s => s.Codigo == codigo.Trim().ToUpper());
}

// Ejecuta una operación con el semáforo tomado: una sola escritura a la vez en la base de datos.
static async Task<IResult> Bloqueado(SemaphoreSlim bloqueo, Func<Task<IResult>> accion)
{
    await bloqueo.WaitAsync();
    try { return await accion(); }
    finally { bloqueo.Release(); }
}

// Carga la sala y al jugador, ejecuta la acción y guarda los cambios, todo con el semáforo tomado.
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

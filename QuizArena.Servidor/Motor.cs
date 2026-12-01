using Microsoft.EntityFrameworkCore;

namespace QuizArena.Servidor;

// Reglas del juego: fases, plazos, corrección y puntos.
public static class Motor
{
    public const int SegundosCuentaAtras = 3, SegundosResultados = 5;

    public static int PuntosBase(string dificultad) => dificultad switch { "Facil" => 100, "Dificil" => 300, _ => 200 };

    // Individual 20/20/30 s; en equipos hay más tiempo para ponerse de acuerdo.
    public static int Plazo(string dificultad, bool equipos) => dificultad switch
    {
        "Facil" => equipos ? 30 : 20,
        "Dificil" => equipos ? 60 : 30,
        _ => equipos ? 45 : 20
    };

    public static int BonoRacha(int racha) => racha >= 5 ? 100 : racha >= 3 ? 50 : 0;

    // Cuanto más rápido, más puntos: del 100 % (al instante) al 50 % (al final del plazo).
    public static int PuntosVelocidad(string dificultad, double segundos, int plazo) =>
        (int)Math.Round(PuntosBase(dificultad) * (1 - 0.5 * Math.Clamp(segundos / plazo, 0, 1)));

    static void AbrirPregunta(Sala sala, Pregunta pregunta, DateTime ahora)
    {
        sala.Fase = Fase.Pregunta;
        sala.InicioPreguntaUtc = ahora;
        sala.FinFaseUtc = ahora.AddSeconds(Plazo(pregunta.Dificultad, sala.Equipos));
        foreach (var p in sala.Participantes)
        {
            p.Respuesta = null; p.RespondidaUtc = null; p.Confirmada = p.AciertoRonda = false; p.PuntosRonda = 0;
        }
    }

    // Avanza la sala si toca: plazo vencido o todos han respondido.
    public static void Avanzar(Sala sala, Dictionary<int, Pregunta> preguntas, DateTime ahora)
    {
        var ids = sala.Ids;
        bool todos = sala.Participantes.All(p => sala.Equipos ? p.Confirmada : p.Respuesta != null);
        if (sala.Fase == Fase.CuentaAtras && ahora >= sala.FinFaseUtc)
            AbrirPregunta(sala, preguntas[ids[0]], ahora);
        else if (sala.Fase == Fase.Pregunta && (ahora >= sala.FinFaseUtc || todos))
        {
            Corregir(sala, preguntas[ids[sala.Indice]]);
            sala.Fase = Fase.Resultados;
            sala.FinFaseUtc = ahora.AddSeconds(SegundosResultados);
        }
        else if (sala.Fase == Fase.Resultados && ahora >= sala.FinFaseUtc)
        {
            if (++sala.Indice < ids.Length) AbrirPregunta(sala, preguntas[ids[sala.Indice]], ahora);
            else { sala.Fase = Fase.Finalizada; sala.FinFaseUtc = null; }
        }
    }

    // En equipos solo cuenta la respuesta confirmada por todos (unanimidad).
    static void Corregir(Sala sala, Pregunta pregunta)
    {
        int plazo = Plazo(pregunta.Dificultad, sala.Equipos);
        foreach (var grupo in sala.Participantes.GroupBy(p => sala.Equipos ? p.Equipo : -p.JugadorId))
        {
            var primero = grupo.First();
            string? respuesta = !sala.Equipos || grupo.All(p => p.Confirmada) ? primero.Respuesta : null;
            foreach (var p in grupo)
            {
                p.AciertoRonda = respuesta == pregunta.Correcta;
                if (!p.AciertoRonda) { p.Racha = 0; continue; } // fallar o no responder: 0 puntos
                p.Racha++; p.Aciertos++;
                double segundos = ((p.RespondidaUtc ?? sala.FinFaseUtc!.Value) - sala.InicioPreguntaUtc!.Value).TotalSeconds;
                p.PuntosRonda = BonoRacha(p.Racha) + (sala.Equipos ? PuntosBase(pregunta.Dificultad)
                    : PuntosVelocidad(pregunta.Dificultad, segundos, plazo));
                p.Puntos += p.PuntosRonda;
            }
        }
    }
}

// Tarea asíncrona en segundo plano: cada 300 ms avanza las partidas en curso.
// Comparte la base de datos con las peticiones, así que usa el mismo semáforo.
public class Supervisor(IServiceScopeFactory fabrica, SemaphoreSlim bloqueo) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        while (!parar.IsCancellationRequested)
        {
            await Task.Delay(300, parar);
            await bloqueo.WaitAsync(parar);
            try
            {
                using var ambito = fabrica.CreateScope();
                var db = ambito.ServiceProvider.GetRequiredService<QuizDb>();
                var activas = await db.Salas.Include(s => s.Participantes)
                    .Where(s => s.Fase == Fase.CuentaAtras || s.Fase == Fase.Pregunta || s.Fase == Fase.Resultados).ToListAsync(parar);
                var ids = activas.SelectMany(s => s.Ids).Distinct().ToList();
                var preguntas = await db.Preguntas.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, parar);
                foreach (var sala in activas) Motor.Avanzar(sala, preguntas, DateTime.UtcNow);
                await db.SaveChangesAsync(parar);
            }
            finally { bloqueo.Release(); }
        }
    }
}

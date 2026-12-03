using Microsoft.EntityFrameworkCore;

namespace QuizArena.Servidor;

// Reglas del juego: fases, plazos, corrección y puntos.
// Es una clase estática "pura": no toca la base de datos, solo modifica los objetos que recibe.
public static class Motor
{
    public const int SegundosCuentaAtras = 3, SegundosResultados = 5;

    // Puntos por acertar según la dificultad.
    public static int PuntosBase(string dificultad) => dificultad switch { "Facil" => 100, "Dificil" => 300, _ => 200 };

    // Segundos para responder. Individual 20/20/30 s; en equipos hay más tiempo para ponerse de acuerdo.
    public static int Plazo(string dificultad, bool equipos) => dificultad switch
    {
        "Facil" => equipos ? 30 : 20,
        "Dificil" => equipos ? 60 : 30,
        _ => equipos ? 45 : 20
    };

    // Bonus por racha: +50 desde 3 aciertos seguidos y +100 desde 5.
    public static int BonoRacha(int racha) => racha >= 5 ? 100 : racha >= 3 ? 50 : 0;

    // Cuanto más rápido, más puntos: del 100 % (al instante) al 50 % (al final del plazo).
    // Ejemplo: pregunta media (200) respondida a mitad de plazo -> 200 * (1 - 0,5 * 0,5) = 150.
    public static int PuntosVelocidad(string dificultad, double segundos, int plazo) =>
        (int)Math.Round(PuntosBase(dificultad) * (1 - 0.5 * Math.Clamp(segundos / plazo, 0, 1)));

    // Pone la sala en fase Pregunta, arranca el reloj y borra las respuestas de la ronda anterior.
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

    // Máquina de estados: avanza la sala a la siguiente fase si toca (plazo vencido o todos han respondido).
    public static void Avanzar(Sala sala, Dictionary<int, Pregunta> preguntas, DateTime ahora)
    {
        var ids = sala.Ids;
        // ¿Han respondido todos? En equipos cuenta la respuesta confirmada, en individual cualquier respuesta.
        bool todos = sala.Participantes.All(p => sala.Equipos ? p.Confirmada : p.Respuesta != null);
        // CuentaAtras terminada -> primera pregunta.
        if (sala.Fase == Fase.CuentaAtras && ahora >= sala.FinFaseUtc)
            AbrirPregunta(sala, preguntas[ids[0]], ahora);
        // Pregunta terminada -> corregir y enseñar resultados.
        else if (sala.Fase == Fase.Pregunta && (ahora >= sala.FinFaseUtc || todos))
        {
            Corregir(sala, preguntas[ids[sala.Indice]]);
            sala.Fase = Fase.Resultados;
            sala.FinFaseUtc = ahora.AddSeconds(SegundosResultados);
        }
        // Resultados vistos -> siguiente pregunta, o fin de partida si era la última.
        else if (sala.Fase == Fase.Resultados && ahora >= sala.FinFaseUtc)
        {
            if (++sala.Indice < ids.Length) AbrirPregunta(sala, preguntas[ids[sala.Indice]], ahora);
            else { sala.Fase = Fase.Finalizada; sala.FinFaseUtc = null; }
        }
    }

    // Reparte los puntos de la pregunta. En equipos solo cuenta la respuesta confirmada por todos (unanimidad).
    static void Corregir(Sala sala, Pregunta pregunta)
    {
        int plazo = Plazo(pregunta.Dificultad, sala.Equipos);
        // Agrupa por equipo; en individual cada jugador es su propio "grupo" (clave -JugadorId).
        foreach (var grupo in sala.Participantes.GroupBy(p => sala.Equipos ? p.Equipo : -p.JugadorId))
        {
            var primero = grupo.First();
            // Respuesta del grupo: en equipos solo vale si todo el equipo la confirmó.
            string? respuesta = !sala.Equipos || grupo.All(p => p.Confirmada) ? primero.Respuesta : null;
            foreach (var p in grupo)
            {
                p.AciertoRonda = respuesta == pregunta.Correcta;
                if (!p.AciertoRonda) { p.Racha = 0; continue; } // fallar o no responder: 0 puntos y se pierde la racha
                p.Racha++; p.Aciertos++;
                double segundos = ((p.RespondidaUtc ?? sala.FinFaseUtc!.Value) - sala.InicioPreguntaUtc!.Value).TotalSeconds;
                // Individual: puntos según velocidad. Equipos: puntos fijos (el equipo entero acierta a la vez).
                p.PuntosRonda = BonoRacha(p.Racha) + (sala.Equipos ? PuntosBase(pregunta.Dificultad)
                    : PuntosVelocidad(pregunta.Dificultad, segundos, plazo));
                p.Puntos += p.PuntosRonda;
            }
        }
    }
}

// PROGRAMACIÓN ASÍNCRONA: tarea en segundo plano (BackgroundService) que cada 300 ms avanza las partidas en curso.
// RECURSO COMPARTIDO: usa la misma base de datos que las peticiones HTTP, así que toma el mismo semáforo
// antes de leer/escribir. Así nunca se pisan el reloj del juego y las respuestas de los jugadores.
public class Supervisor(IServiceScopeFactory fabrica, SemaphoreSlim bloqueo) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        while (!parar.IsCancellationRequested) // hasta que se apague el servidor
        {
            await Task.Delay(300, parar);   // espera sin bloquear ningún hilo
            await bloqueo.WaitAsync(parar); // entra en la sección crítica
            try
            {
                // Un DbContext nuevo en cada vuelta (el DbContext no es seguro entre hilos).
                using var ambito = fabrica.CreateScope();
                var db = ambito.ServiceProvider.GetRequiredService<QuizDb>();
                // Salas con partida en marcha y las preguntas que necesitan.
                var activas = await db.Salas.Include(s => s.Participantes)
                    .Where(s => s.Fase == Fase.CuentaAtras || s.Fase == Fase.Pregunta || s.Fase == Fase.Resultados).ToListAsync(parar);
                var ids = activas.SelectMany(s => s.Ids).Distinct().ToList();
                var preguntas = await db.Preguntas.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, parar);
                foreach (var sala in activas) Motor.Avanzar(sala, preguntas, DateTime.UtcNow);
                await db.SaveChangesAsync(parar);
            }
            finally { bloqueo.Release(); } // libera el semáforo pase lo que pase
        }
    }
}

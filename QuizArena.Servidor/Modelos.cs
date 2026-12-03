using Microsoft.EntityFrameworkCore;

namespace QuizArena.Servidor;

// ENTIDADES: cada clase es una tabla de la base de datos SQLite (Entity Framework Core las crea solo).

// Fases por las que pasa una sala:
// Espera (lobby) -> CuentaAtras (3 s) -> Pregunta -> Resultados (5 s) -> Pregunta... -> Finalizada (podio).
public enum Fase { Espera, CuentaAtras, Pregunta, Resultados, Finalizada }

// Usuario registrado.
public class Jugador
{
    public int Id { get; set; }
    public string Nombre { get; set; } = ""; // único (ver OnModelCreating)
    public string Clave { get; set; } = "";  // hash, nunca la contraseña en claro
}

// Pregunta del banco (se cargan desde Datos/preguntas.json la primera vez).
public class Pregunta
{
    public int Id { get; set; }
    public string Categoria { get; set; } = "";
    public string Dificultad { get; set; } = "Media"; // Facil, Media o Dificil
    public string Enunciado { get; set; } = "";
    public string OpcionA { get; set; } = "";
    public string OpcionB { get; set; } = "";
    public string OpcionC { get; set; } = "";
    public string OpcionD { get; set; } = "";
    public string Correcta { get; set; } = "A"; // letra de la opción correcta
}

// Sala de juego: su configuración y el estado de la partida en curso.
public class Sala
{
    public int Id { get; set; }
    public string Codigo { get; set; } = ""; // código de 8 letras para unirse (único)
    public string Nombre { get; set; } = "";
    public bool Privada { get; set; }         // privada = no sale en la lista, solo se entra con el código
    public bool Equipos { get; set; }         // modo equipos con votación
    public int NumPreguntas { get; set; } = 5;
    public string? Categoria { get; set; }    // null = todas
    public int AnfitrionId { get; set; }      // quien creó la sala (puede iniciar y expulsar)
    // Estado de la partida en curso
    public Fase Fase { get; set; }
    public string PreguntaIds { get; set; } = ""; // ids de las preguntas de esta partida, separados por comas
    public int Indice { get; set; }               // posición de la pregunta actual dentro de PreguntaIds
    public DateTime? InicioPreguntaUtc { get; set; } // para calcular cuánto tardó cada uno en responder
    public DateTime? FinFaseUtc { get; set; }        // cuándo termina la fase actual
    public List<Participante> Participantes { get; set; } = new(); // relación 1 sala - N participantes
    public List<Mensaje> Mensajes { get; set; } = new();           // relación 1 sala - N mensajes
    // PreguntaIds convertido a array (no se guarda en la base de datos).
    public int[] Ids => PreguntaIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
}

// Tabla intermedia Jugador <-> Sala (relación N a N): un jugador dentro de una sala con su marcador.
public class Participante
{
    public int Id { get; set; }
    public int SalaId { get; set; }
    public int JugadorId { get; set; }
    public Jugador? Jugador { get; set; }
    public bool Preparado { get; set; }
    public int Equipo { get; set; } // 0 = sin equipo
    public int Puntos { get; set; }
    public int Aciertos { get; set; }
    public int Racha { get; set; }  // aciertos seguidos (da bonus)
    // Pregunta actual: respuesta (o voto en equipos), cuándo y resultado
    public string? Respuesta { get; set; }
    public DateTime? RespondidaUtc { get; set; }
    public bool Confirmada { get; set; }   // en equipos: el voto del equipo está confirmado
    public int PuntosRonda { get; set; }   // puntos ganados en la última pregunta
    public bool AciertoRonda { get; set; } // si acertó la última pregunta
}

// Mensaje del chat de una sala.
public class Mensaje
{
    public int Id { get; set; }
    public int SalaId { get; set; }
    public string Nombre { get; set; } = ""; // quién lo escribió
    public string Texto { get; set; } = "";
    public DateTime FechaUtc { get; set; }
}

// Contexto de Entity Framework: la puerta de entrada a la base de datos.
public class QuizDb(DbContextOptions<QuizDb> opciones) : DbContext(opciones)
{
    public DbSet<Jugador> Jugadores => Set<Jugador>();
    public DbSet<Pregunta> Preguntas => Set<Pregunta>();
    public DbSet<Sala> Salas => Set<Sala>();
    public DbSet<Participante> Participantes => Set<Participante>();

    // Índices únicos para que no haya duplicados (nombres, preguntas, códigos, jugador repetido en una sala).
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Jugador>().HasIndex(j => j.Nombre).IsUnique();
        b.Entity<Pregunta>().HasIndex(p => p.Enunciado).IsUnique();
        b.Entity<Sala>().HasIndex(s => s.Codigo).IsUnique();
        b.Entity<Sala>().Ignore(s => s.Ids);
        b.Entity<Participante>().HasIndex(p => new { p.SalaId, p.JugadorId }).IsUnique();
    }
}

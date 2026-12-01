using Microsoft.EntityFrameworkCore;

namespace QuizArena.Servidor;

public enum Fase { Espera, CuentaAtras, Pregunta, Resultados, Finalizada }

public class Jugador
{
    public int Id { get; set; }
    public string Nombre { get; set; } = "";
    public string Clave { get; set; } = ""; // hash, nunca la contraseña en claro
}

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
    public string Correcta { get; set; } = "A";
}

public class Sala
{
    public int Id { get; set; }
    public string Codigo { get; set; } = "";
    public string Nombre { get; set; } = "";
    public bool Privada { get; set; }
    public bool Equipos { get; set; }
    public int NumPreguntas { get; set; } = 5;
    public string? Categoria { get; set; }
    public int AnfitrionId { get; set; }
    // Estado de la partida en curso
    public Fase Fase { get; set; }
    public string PreguntaIds { get; set; } = ""; // ids separados por comas
    public int Indice { get; set; }
    public DateTime? InicioPreguntaUtc { get; set; }
    public DateTime? FinFaseUtc { get; set; }
    public List<Participante> Participantes { get; set; } = new();
    public List<Mensaje> Mensajes { get; set; } = new();
    public int[] Ids => PreguntaIds.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
}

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
    public int Racha { get; set; }
    // Pregunta actual: respuesta (o voto en equipos), cuándo y resultado
    public string? Respuesta { get; set; }
    public DateTime? RespondidaUtc { get; set; }
    public bool Confirmada { get; set; }
    public int PuntosRonda { get; set; }
    public bool AciertoRonda { get; set; }
}

public class Mensaje
{
    public int Id { get; set; }
    public int SalaId { get; set; }
    public string Nombre { get; set; } = "";
    public string Texto { get; set; } = "";
    public DateTime FechaUtc { get; set; }
}

public class QuizDb(DbContextOptions<QuizDb> opciones) : DbContext(opciones)
{
    public DbSet<Jugador> Jugadores => Set<Jugador>();
    public DbSet<Pregunta> Preguntas => Set<Pregunta>();
    public DbSet<Sala> Salas => Set<Sala>();
    public DbSet<Participante> Participantes => Set<Participante>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Jugador>().HasIndex(j => j.Nombre).IsUnique();
        b.Entity<Pregunta>().HasIndex(p => p.Enunciado).IsUnique();
        b.Entity<Sala>().HasIndex(s => s.Codigo).IsUnique();
        b.Entity<Sala>().Ignore(s => s.Ids);
        b.Entity<Participante>().HasIndex(p => new { p.SalaId, p.JugadorId }).IsUnique();
    }
}

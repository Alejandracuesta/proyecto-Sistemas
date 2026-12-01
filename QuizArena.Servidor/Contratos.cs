namespace QuizArena.Contratos;

// Datos que viajan entre cliente y servidor (el cliente enlaza este mismo archivo).
public record Credenciales(string Nombre, string Clave);
public record SesionDto(int Id, string Nombre);
public record CrearSalaDto(string Nombre, bool Privada, bool Equipos, int NumPreguntas, string? Categoria);
public record SalaResumenDto(string Codigo, string Nombre, bool Equipos, int Jugadores, string Categoria);
public record TextoDto(string Texto); // respuesta (A-D) o mensaje de chat
public record MensajeDto(string Nombre, string Texto, DateTime FechaUtc);
public record PreguntaDto(string Enunciado, string Categoria, string Dificultad, string[] Opciones);
public record JugadorDto(int Id, string Nombre, bool Preparado, int Equipo, int Puntos, int Aciertos,
    int Racha, string? Respuesta, bool Confirmada, int PuntosRonda, bool AciertoRonda);
public record EstadoSalaDto(string Codigo, string Nombre, bool Equipos, int NumPreguntas, string? Categoria,
    int AnfitrionId, string Fase, int NumeroPregunta, double SegundosRestantes, PreguntaDto? Pregunta,
    string? Correcta, List<JugadorDto> Jugadores, List<MensajeDto> Chat);

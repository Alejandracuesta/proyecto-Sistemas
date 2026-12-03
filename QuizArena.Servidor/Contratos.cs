namespace QuizArena.Contratos;

// DTO (Data Transfer Objects): los datos que viajan en JSON entre cliente y servidor.
// El cliente enlaza este mismo archivo, así los dos lados usan exactamente las mismas clases.

// Nombre y contraseña para registrarse o iniciar sesión.
public record Credenciales(string Nombre, string Clave);
// Lo que devuelve el servidor al registrarse o entrar: quién eres.
public record SesionDto(int Id, string Nombre);
// Para cambiar la contraseña hay que dar la actual y la nueva.
public record CambioClaveDto(string ClaveActual, string ClaveNueva);
// Opciones al crear una sala. Categoria = null significa "todas las categorías".
public record CrearSalaDto(string Nombre, bool Privada, bool Equipos, int NumPreguntas, string? Categoria);
// Una fila de la lista de salas públicas del lobby.
public record SalaResumenDto(string Codigo, string Nombre, bool Equipos, int Jugadores, string Categoria);
// Texto suelto: la respuesta elegida (A-D) o un mensaje de chat.
public record TextoDto(string Texto);
// Un mensaje del chat de la sala.
public record MensajeDto(string Nombre, string Texto, DateTime FechaUtc);
// La pregunta tal como la ve el jugador: sin la respuesta correcta.
public record PreguntaDto(string Enunciado, string Categoria, string Dificultad, string[] Opciones);
// Un jugador dentro de la sala: marcador y lo que ha hecho en la pregunta actual.
public record JugadorDto(int Id, string Nombre, bool Preparado, int Equipo, int Puntos, int Aciertos,
    int Racha, string? Respuesta, bool Confirmada, int PuntosRonda, bool AciertoRonda);
// Foto completa de la sala que el cliente pide cada 0,7 s: fase, pregunta, tiempo, jugadores y chat.
// "Correcta" solo viene rellena en la fase de Resultados, para no chivar la respuesta antes.
public record EstadoSalaDto(string Codigo, string Nombre, bool Equipos, int NumPreguntas, string? Categoria,
    int AnfitrionId, string Fase, int NumeroPregunta, double SegundosRestantes, PreguntaDto? Pregunta,
    string? Correcta, List<JugadorDto> Jugadores, List<MensajeDto> Chat);

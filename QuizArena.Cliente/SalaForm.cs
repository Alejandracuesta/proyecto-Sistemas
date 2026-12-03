using QuizArena.Contratos;

namespace QuizArena.Cliente;

// Sala de espera, partida, podio y chat en una sola ventana. Consulta el estado de forma asíncrona cada 0,7 s.
public class SalaForm : Form
{
    readonly SesionDto yo;
    // "api/salas/{codigo}": base de todas las peticiones de esta sala.
    readonly string ruta;
    readonly Label lblSala, lblFase, lblTiempo, lblPregunta, lblInfo, lblEnhorabuena;
    readonly Button[] opciones = new Button[4];
    readonly Button btnConfirmar, btnPreparado, btnIniciar, btnMusica;
    readonly ListBox lstJugadores, lstChat;
    readonly TextBox txtChat;
    readonly Panel pnlPodio;
    readonly Label[] podioNombres = new Label[3], podioBloques = new Label[3];
    // Polling: cada 0,7 s se pide el estado de la sala al servidor (GET).
    readonly System.Windows.Forms.Timer sondeo = new() { Interval = 700 };
    // Último estado recibido del servidor.
    EstadoSalaDto? estado;
    // ocupado: hay una petición en curso (no se solapan); salido: ya se ha salido de la sala;
    // felicitado: ya se mostró el mensaje de enhorabuena; ultimaCorregida: para sonar el acierto/fallo una sola vez.
    bool ocupado, salido, felicitado;
    int ultimaCorregida;

    public SalaForm(SesionDto sesion, string codigo)
    {
        (yo, ruta) = (sesion, $"api/salas/{codigo}");
        Estilo.Ventana(this, "Sala " + codigo, 1200, 600);
        lblSala = Estilo.Etiqueta(this, "", 20, 12, 640, 28, 12, true);
        lblSala.ForeColor = Estilo.Amarillo;
        lblFase = Estilo.Etiqueta(this, "Conectando...", 20, 44, 640, 26, 12, true);
        btnMusica = Estilo.Boton(this, "", 670, 14, 100, Estilo.Morado, 40);
        btnMusica.Click += (_, _) => { Estilo.AlternarMusica(); TextoMusica(); };
        lblTiempo = Estilo.Etiqueta(this, "--", 780, 14, 100, 40, 18, true);
        (lblTiempo.BackColor, lblTiempo.ForeColor, lblTiempo.TextAlign) = (Estilo.Amarillo, Estilo.Fondo, ContentAlignment.MiddleCenter);

        // Pregunta y los 4 botones de respuesta (A, B, C, D) en una cuadrícula 2x2.
        lblPregunta = Estilo.Etiqueta(this, "", 20, 80, 860, 95, 14, true);
        (lblPregunta.BackColor, lblPregunta.ForeColor, lblPregunta.TextAlign) = (Color.White, Estilo.Fondo, ContentAlignment.MiddleCenter);
        for (int i = 0; i < 4; i++)
        {
            string letra = "ABCD"[i].ToString();
            opciones[i] = Estilo.Boton(this, letra, 20 + i % 2 * 440, 188 + i / 2 * 62, 420, Estilo.Opciones[i], 54);
            opciones[i].Font = new Font("Segoe UI", 11F, FontStyle.Bold);
            opciones[i].FlatAppearance.BorderColor = Color.White;
            opciones[i].Click += async (_, _) => await Responder(letra);
        }
        lblInfo = Estilo.Etiqueta(this, "", 20, 318, 650, 50);
        // Solo en equipos: confirmar el voto del equipo (POST confirmacion).
        btnConfirmar = Estilo.Boton(this, "Confirmar equipo", 680, 320, 200, Estilo.Verde);
        btnConfirmar.Click += async (_, _) => await Enviar(() => Api.Post(ruta + "/confirmacion"));

        // Lista de jugadores / clasificación y botones de la sala (PUT preparado, POST partida).
        lstJugadores = Estilo.Lista(this, 20, 380, 640, 200);
        lstJugadores.Font = new Font("Segoe UI", 10.5F);
        btnPreparado = Estilo.Boton(this, "Estoy preparado", 680, 380, 200, Estilo.Azul);
        btnPreparado.Click += async (_, _) => await Enviar(() => Api.Put(ruta + "/preparado"));
        btnIniciar = Estilo.Boton(this, "Iniciar partida", 680, 430, 200, Estilo.Verde);
        btnIniciar.Click += async (_, _) => await Enviar(() => Api.Post(ruta + "/partida"));
        Estilo.Boton(this, "Copiar código", 680, 480, 200, Estilo.Amarillo).Click += (_, _) => Clipboard.SetText(codigo);
        Estilo.Boton(this, "Salir de la sala", 680, 530, 200, Estilo.Rojo).Click += (_, _) => Close();

        // Chat de la sala
        Estilo.Etiqueta(this, "CHAT", 900, 18, 280, 24, 10, true).ForeColor = Estilo.Amarillo;
        lstChat = Estilo.Lista(this, 900, 46, 280, 480);
        txtChat = Estilo.Caja(this, 900, 544, 195);
        txtChat.MaxLength = 200;
        var btnEnviar = Estilo.Boton(this, "Enviar", 1100, 540, 80, Estilo.Rosa, 34);
        btnEnviar.Click += async (_, _) =>
        {
            if (txtChat.Text.Trim().Length == 0) return;
            await Enviar(() => Api.Post(ruta + "/chat", new TextoDto(txtChat.Text)));
            txtChat.Clear();
        };
        txtChat.Enter += (_, _) => AcceptButton = btnEnviar;

        // Podio (se muestra al terminar, en lugar de la pregunta)
        pnlPodio = Estilo.Poner(this, new Panel { Visible = false }, 20, 80, 860, 290);
        lblEnhorabuena = Estilo.Etiqueta(pnlPodio, "", 0, 0, 860, 50, 17, true);
        (lblEnhorabuena.ForeColor, lblEnhorabuena.TextAlign) = (Estilo.Amarillo, ContentAlignment.MiddleCenter);
        (int x, int alto, Color color)[] columnas = { (330, 150, Estilo.Amarillo), (90, 110, Estilo.Plata), (570, 80, Estilo.Bronce) };
        for (int i = 0; i < 3; i++)
        {
            var (x, alto, color) = columnas[i];
            podioBloques[i] = Estilo.Etiqueta(pnlPodio, "", x, 290 - alto, 200, alto, 28, true);
            (podioBloques[i].BackColor, podioBloques[i].ForeColor, podioBloques[i].TextAlign) = (color, Estilo.Fondo, ContentAlignment.MiddleCenter);
            podioNombres[i] = Estilo.Etiqueta(pnlPodio, "", x - 20, 238 - alto, 240, 50, 10.5F, true);
            podioNombres[i].TextAlign = ContentAlignment.BottomCenter;
        }

        // Al abrir: música y empezar el polling. Al cerrar: parar todo y salir de la sala (DELETE jugadores).
        TextoMusica();
        sondeo.Tick += async (_, _) => await Refrescar();
        Shown += async (_, _) => { Estilo.Musica(true); await Refrescar(); sondeo.Start(); };
        FormClosing += async (_, _) =>
        {
            sondeo.Stop();
            Estilo.Musica(false);
            if (salido) return;
            salido = true;
            try { await Api.Delete(ruta + "/jugadores"); } catch (Exception) { }
        };
    }

    void TextoMusica() => btnMusica.Text = Estilo.MusicaActivada ? "♪ Silenciar" : "♪ Música";

    // Pide el estado al servidor (GET) y repinta la ventana. Si ya hay una petición en marcha, no hace nada.
    async Task Refrescar()
    {
        if (ocupado || salido) return;
        ocupado = true;
        try { Mostrar(await Api.Get<EstadoSalaDto>(ruta)); }
        catch (Exception ex) { lblInfo.Text = ex.Message; }
        finally { ocupado = false; }
    }

    // Ejecuta una acción (POST/PUT) y refresca enseguida; los errores del servidor se muestran en lblInfo.
    async Task Enviar(Func<Task> peticion)
    {
        try { await peticion(); await Refrescar(); }
        catch (Exception ex) { lblInfo.Text = ex.Message; }
    }

    // Pulsar una opción: sonido "pling" y PUT respuesta.
    async Task Responder(string letra)
    {
        if (estado == null || !PuedeResponder(estado)) return;
        Estilo.Pling();
        await Enviar(() => Api.Put(ruta + "/respuesta", new TextoDto(letra)));
    }

    // Mi fila dentro de la lista de jugadores.
    JugadorDto Mio(EstadoSalaDto e) => e.Jugadores.First(j => j.Id == yo.Id);

    // Individual: si aún no he respondido. Equipos: puedo cambiar el voto hasta que se confirme.
    bool PuedeResponder(EstadoSalaDto e) =>
        e.Fase == "Pregunta" && e.SegundosRestantes > 0 && (e.Equipos ? !Mio(e).Confirmada : Mio(e).Respuesta == null);

    // Pinta toda la ventana a partir del estado recibido. Toda la lógica del juego está en el servidor;
    // el cliente solo enseña lo que le dice el servidor.
    void Mostrar(EstadoSalaDto e)
    {
        estado = e;
        var mio = Mio(e);
        bool espera = e.Fase is "Espera" or "Finalizada", enJuego = e.Fase is "Pregunta" or "Resultados";
        lblSala.Text = $"{e.Nombre}  ·  {e.Codigo}  ·  {(e.Equipos ? "Equipos" : "Individual")}  ·  {e.NumPreguntas} preguntas  ·  {e.Categoria ?? "Todas"}";
        lblFase.Text = e.Fase switch
        {
            "Espera" => "Sala de espera: cuando todos estén preparados, el anfitrión inicia la partida",
            "CuentaAtras" => "¡Preparados! La partida empieza enseguida...",
            "Finalizada" => "Clasificación final",
            _ => $"Pregunta {e.NumeroPregunta} de {e.NumPreguntas}"
        };
        lblTiempo.Text = espera ? "--" : $"{Math.Ceiling(e.SegundosRestantes):0}";

        // Pregunta y opciones: la elegida con borde, en resultados ✓ la correcta y ✗ tu fallo
        lblPregunta.Visible = !(pnlPodio.Visible = e.Fase == "Finalizada");
        lblPregunta.Text = e.Pregunta is { } p ? $"{p.Enunciado}\n{p.Categoria} · {p.Dificultad}" : e.Fase == "Espera" ? "Esperando jugadores..." : "";
        for (int i = 0; i < 4; i++)
        {
            string letra = "ABCD"[i].ToString();
            bool correcta = e.Correcta == letra, elegida = mio.Respuesta == letra;
            opciones[i].Visible = enJuego;
            opciones[i].Text = $"{(correcta ? "✓ " : e.Correcta != null && elegida ? "✗ " : "")}{letra}. {e.Pregunta?.Opciones[i]}";
            Estilo.Pintar(opciones[i], e.Correcta == null || correcta ? Estilo.Opciones[i] : elegida ? Estilo.Rojo : Estilo.Tarjeta);
            opciones[i].FlatAppearance.BorderSize = elegida || correcta ? 4 : 0;
        }

        // Equipos: votos de mi equipo y confirmación por unanimidad
        var equipo = e.Jugadores.Where(j => e.Equipos && mio.Equipo > 0 && j.Equipo == mio.Equipo).ToList();
        bool unanimidad = equipo.Count > 0 && equipo.All(j => j.Respuesta != null && j.Respuesta == mio.Respuesta);
        btnConfirmar.Visible = e.Equipos && e.Fase == "Pregunta";
        btnConfirmar.Enabled = unanimidad && !mio.Confirmada;
        lblInfo.Text = e.Fase switch
        {
            "Pregunta" when e.Equipos => $"Equipo {mio.Equipo}: " + string.Join("  ·  ", equipo.Select(j => $"{j.Nombre}: {j.Respuesta ?? "—"}")) +
                (mio.Confirmada ? "   → Confirmada" : unanimidad ? "   → ¡Unanimidad! Podéis confirmar" : "   → Votad la misma opción"),
            "Pregunta" => mio.Respuesta == null ? "Elige una respuesta: cuanto antes, más puntos" : $"Has respondido {mio.Respuesta}. Esperando al resto...",
            "Resultados" => mio.AciertoRonda ? $"¡Correcto! +{mio.PuntosRonda} puntos" : $"Incorrecto. La respuesta era la {e.Correcta}",
            _ => ""
        };
        // Sonido de acierto o fallo, una sola vez por pregunta.
        if (e.Fase == "Resultados" && ultimaCorregida != e.NumeroPregunta)
        {
            ultimaCorregida = e.NumeroPregunta;
            if (mio.AciertoRonda) Estilo.Acierto(); else Estilo.Fallo();
        }

        // Botones de la sala de espera ("Iniciar" solo lo ve el anfitrión).
        btnPreparado.Visible = espera;
        btnPreparado.Text = mio.Preparado ? "No estoy preparado" : "Estoy preparado";
        btnIniciar.Visible = espera && e.AnfitrionId == yo.Id;
        btnIniciar.Text = e.Fase == "Finalizada" ? "Revancha" : "Iniciar partida";

        // Jugadores (en espera) o clasificación
        var ranking = Clasificacion(e, mio);
        var lineas = e.Fase == "Espera"
            ? e.Jugadores.Select(j => $"{(j.Preparado || j.Id == e.AnfitrionId ? "✔" : "…")}  {j.Nombre}{(j.Id == e.AnfitrionId ? "  (anfitrión)" : "")}{(j.Id == yo.Id ? "  [tú]" : "")}")
            : ranking.Select(r => $"{r.Puesto}.  {r.Nombre}{(r.Mio ? "  [tú]" : "")}  —  {r.Puntos} puntos{r.Extra}");
        Rellenar(lstJugadores, lineas);
        Rellenar(lstChat, e.Chat.Select(m => $"{m.FechaUtc.ToLocalTime():HH:mm} {m.Nombre}: {m.Texto}"));
        if (e.Fase == "Finalizada") MostrarPodio(ranking); else felicitado = false;
    }

    // Solo repinta la lista si ha cambiado (evita parpadeos); el chat baja al último mensaje.
    static void Rellenar(ListBox lista, IEnumerable<string> lineas)
    {
        var nuevas = lineas.ToArray();
        if (nuevas.SequenceEqual(lista.Items.Cast<string>())) return;
        lista.BeginUpdate();
        lista.Items.Clear();
        lista.Items.AddRange(nuevas);
        lista.EndUpdate();
        if (nuevas.Length > 0) lista.TopIndex = nuevas.Length - 1;
    }

    // Una fila de la clasificación.
    record Fila(int Puesto, string Nombre, int Puntos, bool Mio, string Extra);

    // Clasificación por jugador o por equipo (los empatados a puntos comparten puesto).
    List<Fila> Clasificacion(EstadoSalaDto e, JugadorDto mio)
    {
        var filas = e.Equipos && e.Jugadores.All(j => j.Equipo > 0)
            ? e.Jugadores.GroupBy(j => j.Equipo).Select(g => (Nombre: $"Equipo {g.Key} ({string.Join(", ", g.Select(j => j.Nombre))})",
                g.First().Puntos, Mio: g.Key == mio.Equipo, Extra: $" · {g.First().Aciertos} aciertos"))
            : e.Jugadores.Select(j => (Nombre: j.Nombre, j.Puntos, Mio: j.Id == yo.Id,
                Extra: $" · {j.Aciertos} aciertos · racha {j.Racha}" + (e.Fase == "Resultados" ? (j.AciertoRonda ? $"  (+{j.PuntosRonda})" : "  (✗)") : "")));
        var orden = filas.OrderByDescending(f => f.Puntos).ToList();
        return orden.Select(f => new Fila(orden.FindIndex(o => o.Puntos == f.Puntos) + 1, f.Nombre, f.Puntos, f.Mio, f.Extra)).ToList();
    }

    // Podio con los 3 primeros y mensaje de enhorabuena (con sonido y ventana si has ganado tú).
    void MostrarPodio(List<Fila> ranking)
    {
        for (int i = 0; i < 3; i++)
        {
            podioNombres[i].Visible = podioBloques[i].Visible = i < ranking.Count;
            if (i >= ranking.Count) continue;
            podioNombres[i].Text = $"{ranking[i].Nombre}\n{ranking[i].Puntos} puntos";
            podioBloques[i].Text = $"{ranking[i].Puesto}º";
        }
        bool gano = ranking.Any(r => r.Mio && r.Puesto == 1 && r.Puntos > 0);
        lblEnhorabuena.Text = gano ? "¡ENHORABUENA! Has quedado en primer puesto"
            : ranking.FirstOrDefault() is { Puntos: > 0 } primero ? $"¡Enhorabuena, {primero.Nombre}!" : "Partida terminada";
        if (!gano || felicitado) return;
        felicitado = true;
        Estilo.Acierto();
        BeginInvoke(new Action(() => MessageBox.Show(this, $"¡Enhorabuena, {yo.Nombre}!\nHas quedado en primer puesto.", "¡Primer puesto!")));
    }
}

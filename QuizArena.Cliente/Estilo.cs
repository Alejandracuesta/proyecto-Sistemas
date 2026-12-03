using System.Media;
using System.Runtime.InteropServices;

namespace QuizArena.Cliente;

// Aspecto de trivial (colores y controles), efectos de sonido y música, todo generado por código.
public static class Estilo
{
    // Paleta de colores de trivial (fondo azul oscuro y colores vivos para las opciones).
    public static readonly Color Fondo = Color.FromArgb(27, 31, 59), Tarjeta = Color.FromArgb(50, 56, 102),
        Texto = Color.FromArgb(240, 242, 255), Suave = Color.FromArgb(170, 176, 214),
        Azul = Color.FromArgb(46, 134, 222), Rosa = Color.FromArgb(232, 67, 147), Amarillo = Color.FromArgb(247, 183, 49),
        Verde = Color.FromArgb(32, 191, 107), Naranja = Color.FromArgb(250, 130, 49), Morado = Color.FromArgb(136, 84, 208),
        Rojo = Color.FromArgb(235, 59, 90), Plata = Color.FromArgb(190, 195, 205), Bronce = Color.FromArgb(205, 127, 50);
    // Color de cada opción: A azul, B rosa, C amarillo, D verde.
    public static readonly Color[] Opciones = { Azul, Rosa, Amarillo, Verde };

    // Configura una ventana: título, tamaño, colores, fuente y centrada en pantalla.
    public static void Ventana(Form f, string titulo, int ancho, int alto)
    {
        (f.Text, f.ClientSize, f.BackColor, f.ForeColor) = ("Quiz Arena - " + titulo, new Size(ancho, alto), Fondo, Texto);
        (f.Font, f.StartPosition, f.FormBorderStyle, f.MaximizeBox) = (new Font("Segoe UI", 10F), FormStartPosition.CenterScreen, FormBorderStyle.FixedSingle, false);
    }

    // Coloca cualquier control en (x, y) con su tamaño y lo añade a la ventana o panel. Lo usan todos los demás.
    public static T Poner<T>(Control padre, T control, int x, int y, int ancho, int alto) where T : Control
    {
        control.SetBounds(x, y, ancho, alto);
        padre.Controls.Add(control);
        return control;
    }

    // Atajos para crear etiquetas, cajas de texto, listas y botones ya con el estilo del juego.
    public static Label Etiqueta(Control padre, string texto, int x, int y, int ancho, int alto = 24, float tam = 10, bool negrita = false) =>
        Poner(padre, new Label { Text = texto, Font = new Font("Segoe UI", tam, negrita ? FontStyle.Bold : FontStyle.Regular) }, x, y, ancho, alto);

    public static TextBox Caja(Control padre, int x, int y, int ancho) =>
        Poner(padre, new TextBox { BackColor = Tarjeta, ForeColor = Texto, BorderStyle = BorderStyle.FixedSingle }, x, y, ancho, 28);

    public static ListBox Lista(Control padre, int x, int y, int ancho, int alto) =>
        Poner(padre, new ListBox { BackColor = Tarjeta, ForeColor = Texto, BorderStyle = BorderStyle.None }, x, y, ancho, alto);

    public static Button Boton(Control padre, string texto, int x, int y, int ancho, Color color, int alto = 38)
    {
        var b = Poner(padre, new Button { Text = texto, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 10F, FontStyle.Bold) }, x, y, ancho, alto);
        b.FlatAppearance.BorderSize = 0;
        Pintar(b, color);
        return b;
    }

    // Cambia el color de un botón (texto oscuro sobre amarillo para que se lea).
    public static void Pintar(Button b, Color color) => (b.BackColor, b.ForeColor) = (color, color == Amarillo ? Fondo : Color.White);

    // ---------- Efectos de sonido (notas: frecuencia en Hz y duración en segundos) ----------
    // Los sonidos no son archivos: se generan como ondas (WAV en memoria) al arrancar.
    // Muestras por segundo del audio.
    const int Muestreo = 22050;
    static readonly SoundPlayer pling = Efecto((1568, .06), (2093, .25)), acierto = Efecto((1047, .1), (1568, .3)), fallo = Efecto((233, .22), (185, .4));
    public static void Pling() => Tocar(pling);
    public static void Acierto() => Tocar(acierto);
    public static void Fallo() => Tocar(fallo);
    static void Tocar(SoundPlayer sonido) { try { sonido.Play(); } catch (Exception) { } } // sin altavoces: se ignora

    // Crea un efecto juntando varias notas.
    static SoundPlayer Efecto(params (double Hz, double Seg)[] notas) =>
        new(new MemoryStream(Wav(notas.SelectMany(n => Nota(n.Hz, n.Seg, 10000, 6)))));

    // Genera una nota: onda senoidal (más un armónico) con un ataque y una caída suaves (envolvente).
    static IEnumerable<short> Nota(double hz, double seg, double volumen, double caida)
    {
        int n = (int)(seg * Muestreo);
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Muestreo, envolvente = Math.Min(1, t / 0.005) * Math.Exp(-t * caida) * Math.Min(1, (n - i) / (0.01 * Muestreo));
            yield return (short)((Math.Sin(2 * Math.PI * hz * t) + 0.3 * Math.Sin(6 * Math.PI * hz * t)) * envolvente * volumen);
        }
    }

    // Empaqueta las muestras en formato WAV (cabecera RIFF + datos de 16 bits, mono).
    static byte[] Wav(IEnumerable<short> muestras)
    {
        var datos = muestras.ToArray();
        var memoria = new MemoryStream();
        var w = new BinaryWriter(memoria);
        w.Write("RIFF"u8); w.Write(36 + datos.Length * 2); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(Muestreo); w.Write(Muestreo * 2); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(datos.Length * 2);
        foreach (short m in datos) w.Write(m);
        return memoria.ToArray();
    }

    // ---------- Música de fondo: melodía propia en bucle, con el reproductor de Windows (MCI) ----------
    // Se puede silenciar con el botón "♪" de la sala.
    public static bool MusicaActivada { get; private set; } = true;
    // Función de Windows para reproducir audio (MCI). Permite la música en bucle a la vez que los efectos.
    [DllImport("winmm.dll", EntryPoint = "mciSendStringW", CharSet = CharSet.Unicode)]
    static extern int Mci(string orden, IntPtr respuesta, int longitud, IntPtr ventana);

    // Arranca (o para) la música. La melodía se guarda una vez en un .wav temporal y se reproduce en bucle.
    public static void Musica(bool sonar)
    {
        try
        {
            Mci("close quizmusica", 0, 0, 0);
            if (!sonar || !MusicaActivada) return;
            string archivo = Path.Combine(Path.GetTempPath(), "QuizArena_musica_v2.wav");
            if (!File.Exists(archivo)) File.WriteAllBytes(archivo, CrearMusica());
            Mci($"open \"{archivo}\" type mpegvideo alias quizmusica", 0, 0, 0);
            Mci("setaudio quizmusica volume to 250", 0, 0, 0);
            Mci("play quizmusica repeat", 0, 0, 0);
        }
        catch (Exception) { } // sin audio: el juego sigue sin música
    }

    // Botón de silenciar / activar la música.
    public static void AlternarMusica() { MusicaActivada = !MusicaActivada; Musica(MusicaActivada); }

    // 8 compases (Do, Lam, Fa, Sol...): melodía y bajo a corcheas, a 132 pulsos por minuto.
    static byte[] CrearMusica()
    {
        int[] melodia = { 72,76,79,76,84,79,76,79, 72,76,81,76,84,81,76,81, 72,77,81,77,84,81,77,81, 74,79,83,79,86,83,79,83,
                          84,0,81,84,89,0,84,81, 86,0,83,86,91,0,86,83, 83,0,79,83,88,0,83,79, 86,84,83,81,79,77,76,74 };
        int[] raices = { 48, 45, 41, 43, 41, 43, 40, 43 };
        double Frecuencia(int midi) => 440 * Math.Pow(2, (midi - 69) / 12.0);
        return Wav(melodia.SelectMany((nota, i) => Nota(Frecuencia(nota), .227, nota > 0 ? 4000 : 0, 4)
            .Zip(Nota(Frecuencia(raices[i / 8] + new[] { 0, 12, 7, 12 }[i % 4]), .227, 4500, 3), (a, b) => (short)(a + b))));
    }
}

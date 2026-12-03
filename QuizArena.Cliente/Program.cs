namespace QuizArena.Cliente;

// CLIENTE (Windows Forms): punto de entrada. Abre la ventana de acceso; el resto de ventanas se abren desde ella.
static class Program
{
    [STAThread] // Windows Forms necesita un hilo STA para la interfaz
    static void Main()
    {
        ApplicationConfiguration.Initialize(); // estilos visuales y ajustes de DPI del .csproj
        Application.Run(new AccesoForm());
    }
}

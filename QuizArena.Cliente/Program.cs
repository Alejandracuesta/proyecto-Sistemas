namespace QuizArena.Cliente;

static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new AccesoForm());
    }
}

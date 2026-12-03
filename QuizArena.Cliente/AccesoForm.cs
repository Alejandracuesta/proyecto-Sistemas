using QuizArena.Contratos;

namespace QuizArena.Cliente;

// Primera ventana: registro e inicio de sesión.
public class AccesoForm : Form
{
    readonly TextBox txtNombre, txtClave;
    readonly Label lblEstado; // aquí se muestran los errores

    // Los controles se crean por código (sin diseñador) con las ayudas de Estilo.cs.
    public AccesoForm()
    {
        Estilo.Ventana(this, "Acceso", 460, 330);
        Estilo.Etiqueta(this, "QUIZ ARENA", 30, 18, 400, 52, 26, true).ForeColor = Estilo.Amarillo;
        Estilo.Etiqueta(this, "Nombre de jugador", 30, 88, 200);
        txtNombre = Estilo.Caja(this, 30, 112, 400);
        txtNombre.MaxLength = 20;
        Estilo.Etiqueta(this, "Contraseña", 30, 150, 200);
        txtClave = Estilo.Caja(this, 30, 174, 400);
        txtClave.UseSystemPasswordChar = true; // muestra puntos en vez de letras

        // Los eventos son async para no congelar la ventana mientras se espera al servidor.
        Estilo.Boton(this, "Registrarse", 30, 224, 195, Estilo.Azul).Click += async (_, _) => await Acceder(registrar: true);
        var entrar = Estilo.Boton(this, "Iniciar sesión", 235, 224, 195, Estilo.Verde);
        entrar.Click += async (_, _) => await Acceder(registrar: false);
        AcceptButton = entrar; // la tecla Enter pulsa "Iniciar sesión"

        lblEstado = Estilo.Etiqueta(this, "Arranca primero el servidor (http://localhost:5080)", 30, 276, 400, 40);
        lblEstado.ForeColor = Estilo.Suave;
    }

    // Registra (si se pide) e inicia sesión; después abre el lobby y, al cerrarlo, cierra la sesión.
    async Task Acceder(bool registrar)
    {
        var datos = new Credenciales(txtNombre.Text.Trim(), txtClave.Text);
        SesionDto sesion;
        try
        {
            if (registrar) await Api.Post<SesionDto>("api/acceso/registrar", datos); // POST registrar
            sesion = await Api.Post<SesionDto>("api/acceso/sesion", datos);           // POST sesión (cookie)
        }
        catch (Exception ex) { lblEstado.Text = ex.Message; return; }

        Hide();
        try
        {
            using var lobby = new LobbyForm(sesion);
            lobby.ShowDialog(); // se queda aquí hasta que se cierra el lobby
            await Api.Delete("api/acceso/sesion"); // DELETE sesión (logout)
            lblEstado.Text = "Sesión cerrada";
        }
        catch (Exception ex) { lblEstado.Text = ex.Message; }
        finally { txtClave.Clear(); Show(); }
    }
}

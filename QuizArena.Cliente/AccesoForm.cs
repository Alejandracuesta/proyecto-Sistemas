using QuizArena.Contratos;

namespace QuizArena.Cliente;

// Registro e inicio de sesión.
public class AccesoForm : Form
{
    readonly TextBox txtNombre, txtClave;
    readonly Label lblEstado;

    public AccesoForm()
    {
        Estilo.Ventana(this, "Acceso", 460, 330);
        Estilo.Etiqueta(this, "QUIZ ARENA", 30, 18, 400, 52, 26, true).ForeColor = Estilo.Amarillo;
        Estilo.Etiqueta(this, "Nombre de jugador", 30, 88, 200);
        txtNombre = Estilo.Caja(this, 30, 112, 400);
        txtNombre.MaxLength = 20;
        Estilo.Etiqueta(this, "Contraseña", 30, 150, 200);
        txtClave = Estilo.Caja(this, 30, 174, 400);
        txtClave.UseSystemPasswordChar = true;

        Estilo.Boton(this, "Registrarse", 30, 224, 195, Estilo.Azul).Click += async (_, _) => await Acceder(registrar: true);
        var entrar = Estilo.Boton(this, "Iniciar sesión", 235, 224, 195, Estilo.Verde);
        entrar.Click += async (_, _) => await Acceder(registrar: false);
        AcceptButton = entrar;

        lblEstado = Estilo.Etiqueta(this, "Arranca primero el servidor (http://localhost:5080)", 30, 276, 400, 40);
        lblEstado.ForeColor = Estilo.Suave;
    }

    async Task Acceder(bool registrar)
    {
        var datos = new Credenciales(txtNombre.Text.Trim(), txtClave.Text);
        SesionDto sesion;
        try
        {
            if (registrar) await Api.Post<SesionDto>("api/acceso/registrar", datos);
            sesion = await Api.Post<SesionDto>("api/acceso/sesion", datos);
        }
        catch (Exception ex) { lblEstado.Text = ex.Message; return; }

        Hide();
        try
        {
            using var lobby = new LobbyForm(sesion);
            lobby.ShowDialog();
            await Api.Delete("api/acceso/sesion");
            lblEstado.Text = "Sesión cerrada";
        }
        catch (Exception ex) { lblEstado.Text = ex.Message; }
        finally { txtClave.Clear(); Show(); }
    }
}

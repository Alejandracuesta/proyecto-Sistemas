using QuizArena.Contratos;

namespace QuizArena.Cliente;

// Crear una sala, ver las salas públicas o entrar con un código.
public class LobbyForm : Form
{
    // Quién soy (id y nombre) según el servidor.
    readonly SesionDto yo;
    readonly TextBox txtNombre, txtCodigo;
    readonly CheckBox chkPrivada, chkEquipos;
    readonly ComboBox cboPreguntas, cboCategoria;
    readonly ListBox lstSalas;
    readonly Label lblEstado;
    // Temporizador que recarga la lista de salas cada 3 s.
    readonly System.Windows.Forms.Timer refresco = new() { Interval = 3000 };
    // Salas mostradas en la lista (mismo orden que lstSalas).
    List<SalaResumenDto> salas = new();

    public LobbyForm(SesionDto sesion)
    {
        yo = sesion;
        Estilo.Ventana(this, "Salas", 820, 430);
        Estilo.Etiqueta(this, $"Hola, {yo.Nombre}", 20, 15, 500, 34, 16, true).ForeColor = Estilo.Amarillo;

        // Crear sala
        Estilo.Etiqueta(this, "CREAR SALA", 20, 65, 300, 24, 10, true).ForeColor = Estilo.Amarillo;
        Estilo.Etiqueta(this, "Nombre", 20, 95, 120);
        txtNombre = Estilo.Caja(this, 20, 120, 340);
        txtNombre.Text = $"Sala de {yo.Nombre}";
        chkPrivada = Estilo.Poner(this, new CheckBox { Text = "Privada (solo con código)" }, 20, 160, 220, 26);
        chkEquipos = Estilo.Poner(this, new CheckBox { Text = "Por equipos (4 a 12)" }, 20, 190, 220, 26);
        Estilo.Etiqueta(this, "Preguntas", 20, 225, 120);
        cboPreguntas = Estilo.Poner(this, Combo("5", "10", "15"), 20, 250, 100, 28);
        Estilo.Etiqueta(this, "Categoría", 140, 225, 120);
        cboCategoria = Estilo.Poner(this, Combo("Todas"), 140, 250, 220, 28);
        // POST api/salas: crea la sala y entra en ella.
        Estilo.Boton(this, "Crear sala", 20, 300, 340, Estilo.Verde).Click += async (_, _) =>
            await Entrar(() => Api.Post<string>("api/salas", new CrearSalaDto(txtNombre.Text, chkPrivada.Checked,
                chkEquipos.Checked, int.Parse(cboPreguntas.Text), cboCategoria.SelectedIndex > 0 ? cboCategoria.Text : null)));

        // Unirse
        Estilo.Etiqueta(this, "SALAS PÚBLICAS", 400, 65, 300, 24, 10, true).ForeColor = Estilo.Amarillo;
        lstSalas = Estilo.Lista(this, 400, 95, 400, 150);
        Estilo.Boton(this, "Actualizar", 400, 252, 195, Estilo.Morado).Click += async (_, _) => await CargarSalas();
        Estilo.Boton(this, "Unirse a la seleccionada", 605, 252, 195, Estilo.Azul).Click += async (_, _) =>
        {
            if (lstSalas.SelectedIndex >= 0) await Unirse(salas[lstSalas.SelectedIndex].Codigo);
        };
        txtCodigo = Estilo.Caja(this, 400, 305, 195);
        txtCodigo.PlaceholderText = "Código de 8 caracteres";
        txtCodigo.CharacterCasing = CharacterCasing.Upper;
        Estilo.Boton(this, "Entrar con código", 605, 300, 195, Estilo.Naranja).Click += async (_, _) => await Unirse(txtCodigo.Text.Trim());

        lblEstado = Estilo.Etiqueta(this, "", 20, 360, 780, 50);
        lblEstado.ForeColor = Estilo.Suave;

        // Al abrir la ventana: cargar categorías (GET), cargar salas (GET) y empezar el refresco automático.
        refresco.Tick += async (_, _) => await CargarSalas();
        Shown += async (_, _) =>
        {
            try { foreach (var c in await Api.Get<List<string>>("api/categorias")) cboCategoria.Items.Add(c); }
            catch (Exception ex) { lblEstado.Text = ex.Message; }
            await CargarSalas();
            refresco.Start();
        };
        FormClosed += (_, _) => refresco.Dispose();
    }

    // Crea un desplegable de solo lectura con las opciones dadas.
    static ComboBox Combo(params string[] opciones)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Estilo.Tarjeta, ForeColor = Estilo.Texto };
        combo.Items.AddRange(opciones);
        combo.SelectedIndex = 0;
        return combo;
    }

    // GET api/salas: lista de salas públicas en espera.
    async Task CargarSalas()
    {
        try
        {
            salas = await Api.Get<List<SalaResumenDto>>("api/salas");
            lstSalas.Items.Clear();
            foreach (var s in salas)
                lstSalas.Items.Add($"{s.Nombre}  ·  {(s.Equipos ? "Equipos" : "Individual")}  ·  {s.Categoria}  ·  {s.Jugadores} jugadores");
        }
        catch (Exception ex) { lblEstado.Text = ex.Message; }
    }

    // POST api/salas/{codigo}/jugadores: unirse con el código.
    Task Unirse(string codigo) => Entrar(() => Api.Post<string>($"api/salas/{codigo}/jugadores"));

    // Crea o se une a una sala y abre la sala; al cerrarla, vuelve aquí.
    async Task Entrar(Func<Task<string>> accion)
    {
        string codigo;
        try { codigo = await accion(); }
        catch (Exception ex) { lblEstado.Text = ex.Message; return; }

        refresco.Stop();
        Hide();
        using (var sala = new SalaForm(yo, codigo)) sala.ShowDialog();
        Show();
        lblEstado.Text = "";
        await CargarSalas();
        refresco.Start();
    }
}

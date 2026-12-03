using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace QuizArena.Cliente;

// Cliente REST asíncrono (GET, POST, PUT y DELETE). Cada ventana del programa tiene su propia sesión (cookie).
// Todas las ventanas llaman al servidor a través de esta clase: es la única que sabe hablar HTTP.
public static class Api
{
    // Un solo HttpClient para todo el programa. El CookieContainer guarda la cookie de sesión y la reenvía sola.
    static readonly HttpClient http = new(new HttpClientHandler { CookieContainer = new CookieContainer() })
    {
        BaseAddress = new Uri("http://localhost:5080/"), // dirección del servidor
        Timeout = TimeSpan.FromSeconds(10)
    };

    // Atajos para cada verbo HTTP. <T> es el tipo que se espera recibir en la respuesta.
    public static Task<T> Get<T>(string ruta) => Pedir<T>(HttpMethod.Get, ruta);
    public static Task<T> Post<T>(string ruta, object? cuerpo = null) => Pedir<T>(HttpMethod.Post, ruta, cuerpo);
    public static Task Post(string ruta, object? cuerpo = null) => Pedir<object>(HttpMethod.Post, ruta, cuerpo);
    public static Task Put(string ruta, object? cuerpo = null) => Pedir<object>(HttpMethod.Put, ruta, cuerpo);
    public static Task Delete(string ruta) => Pedir<object>(HttpMethod.Delete, ruta);

    // Envía la petición y devuelve el cuerpo, o lanza una excepción con el mensaje de error del servidor.
    static async Task<T> Pedir<T>(HttpMethod metodo, string ruta, object? cuerpo = null)
    {
        // El cuerpo (si lo hay) se convierte a JSON.
        using var peticion = new HttpRequestMessage(metodo, ruta) { Content = cuerpo == null ? null : JsonContent.Create(cuerpo) };
        using var respuesta = await http.SendAsync(peticion); // await: la ventana no se congela mientras espera
        if (!respuesta.IsSuccessStatusCode)
        {
            // El servidor manda los errores como { "mensaje": "..." }; si no se puede leer, se usa el código.
            string mensaje = $"Error {(int)respuesta.StatusCode}";
            try { mensaje = (await respuesta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mensaje").GetString() ?? mensaje; }
            catch (Exception) { }
            throw new InvalidOperationException(mensaje);
        }
        // 204 No Content o llamadas que no esperan nada: no hay cuerpo que leer.
        bool sinCuerpo = typeof(T) == typeof(object) || respuesta.StatusCode == HttpStatusCode.NoContent;
        return sinCuerpo ? default! : (await respuesta.Content.ReadFromJsonAsync<T>())!;
    }
}

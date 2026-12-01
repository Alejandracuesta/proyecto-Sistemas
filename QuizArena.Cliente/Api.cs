using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace QuizArena.Cliente;

// Cliente REST asíncrono (GET, POST, PUT y DELETE). Cada ventana del programa tiene su propia sesión (cookie).
public static class Api
{
    static readonly HttpClient http = new(new HttpClientHandler { CookieContainer = new CookieContainer() })
    {
        BaseAddress = new Uri("http://localhost:5080/"),
        Timeout = TimeSpan.FromSeconds(10)
    };

    public static Task<T> Get<T>(string ruta) => Pedir<T>(HttpMethod.Get, ruta);
    public static Task<T> Post<T>(string ruta, object? cuerpo = null) => Pedir<T>(HttpMethod.Post, ruta, cuerpo);
    public static Task Post(string ruta, object? cuerpo = null) => Pedir<object>(HttpMethod.Post, ruta, cuerpo);
    public static Task Put(string ruta, object? cuerpo = null) => Pedir<object>(HttpMethod.Put, ruta, cuerpo);
    public static Task Delete(string ruta) => Pedir<object>(HttpMethod.Delete, ruta);

    // Envía la petición y devuelve el cuerpo, o lanza una excepción con el mensaje de error del servidor.
    static async Task<T> Pedir<T>(HttpMethod metodo, string ruta, object? cuerpo = null)
    {
        using var peticion = new HttpRequestMessage(metodo, ruta) { Content = cuerpo == null ? null : JsonContent.Create(cuerpo) };
        using var respuesta = await http.SendAsync(peticion);
        if (!respuesta.IsSuccessStatusCode)
        {
            string mensaje = $"Error {(int)respuesta.StatusCode}";
            try { mensaje = (await respuesta.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mensaje").GetString() ?? mensaje; }
            catch (Exception) { }
            throw new InvalidOperationException(mensaje);
        }
        bool sinCuerpo = typeof(T) == typeof(object) || respuesta.StatusCode == HttpStatusCode.NoContent;
        return sinCuerpo ? default! : (await respuesta.Content.ReadFromJsonAsync<T>())!;
    }
}

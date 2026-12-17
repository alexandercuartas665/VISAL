using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Visal.Application.Tenancy.Forms;

/// <summary>
/// Huella del CONTENIDO de un formulario, para saber si cambio desde que se aprobo. No cuenta los valores por defecto: el
/// disenador los escribe al guardar y cada version de la aplicacion puede traer casillas nuevas, y nada de eso cambia el formato.
/// </summary>
public static class FormSchemaHuella
{
    private static readonly JsonSerializerOptions SinDefectos = new(FormSchema.JsonOptions)
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitirDefectos } }
    };

    public static string De(string? schemaJson)
    {
        string contenido;
        try
        {
            contenido = JsonSerializer.Deserialize<FormSchema>(schemaJson ?? "", SinDefectos) is { } s
                ? JsonSerializer.Serialize(s, SinDefectos) : "";
        }
        catch (JsonException) { contenido = schemaJson ?? ""; }   // ilegible: cuenta el texto tal cual
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contenido)));
    }

    private static void OmitirDefectos(JsonTypeInfo tipo)
    {
        if (tipo.Kind != JsonTypeInfoKind.Object || tipo.CreateObject is null) return;
        var crear = tipo.CreateObject;
        // El modelo le inventa un id al nodo que no lo trae: aqui queda vacio, o la huella cambiaria en cada lectura.
        var id = tipo.Properties.FirstOrDefault(p => p.Name == "id" && p.PropertyType == typeof(string));
        tipo.CreateObject = () => { var o = crear(); id?.Set?.Invoke(o, ""); return o; };
        var nuevo = tipo.CreateObject();
        foreach (var p in tipo.Properties)
        {
            if (p.Get is null) continue;
            var defecto = p.Get(nuevo);
            p.ShouldSerialize = (_, valor) => valor is not null && !Equals(valor, defecto);
        }
    }
}

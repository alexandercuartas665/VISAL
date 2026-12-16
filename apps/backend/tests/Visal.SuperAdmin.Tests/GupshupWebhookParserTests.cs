using System.Text.Json;
using Visal.Application.Tenancy;
using Visal.SuperAdmin.RealTime;
using Xunit;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// IMP-124: fija por prueba lo que antes solo se podia comprobar con el log temporal [DIAG-INBOUND]: la respuesta al
/// boton de una plantilla se reconoce igual si llega como "button" (Android) o como "interactive" (iPhone).
/// Datos ficticios.
/// </summary>
public sealed class GupshupWebhookParserTests
{
    private static IngestMessageRequest? Parse(string tipo, string contenido)
    {
        using var doc = JsonDocument.Parse("""
            {"app":"Demo","timestamp":1700000000000,"version":2,"type":"message",
             "payload":{"id":"msg-1","source":"570000000000","type":"@TIPO","payload":@CONTENIDO,
                        "sender":{"phone":"570000000000","name":"Prueba"}}}
            """.Replace("@TIPO", tipo).Replace("@CONTENIDO", contenido));
        return GupshupWebhookParser.Parse(doc.RootElement);
    }

    [Theory]
    [InlineData("button", """{"title":"Enviar enlace"}""")]
    [InlineData("quick_reply", """{"text":"Enviar enlace"}""")]
    [InlineData("button_reply", """{"reply":{"title":"Enviar enlace"}}""")]
    [InlineData("interactive", """{"button_reply":{"id":"1","title":"Enviar enlace"}}""")]
    [InlineData("interactive", """{"interactive":{"button_reply":{"id":"1","title":"Enviar enlace"}}}""")]
    [InlineData("interactive", """{"list_reply":{"id":"1","title":"Enviar enlace"}}""")]
    public void Respuesta_a_boton_es_button_reply_con_su_titulo(string tipo, string contenido)
    {
        var r = Parse(tipo, contenido);

        Assert.NotNull(r);
        Assert.Equal("button_reply", r.MessageType);
        Assert.Equal("Enviar enlace", r.Body);
        Assert.Equal("570000000000", r.ContactPhone);
    }

    [Fact]
    public void Boton_sin_titulo_no_se_pierde()
    {
        var r = Parse("interactive", "{}");

        Assert.NotNull(r);
        Assert.Equal("button_reply", r.MessageType);
        Assert.Equal("(boton)", r.Body);
    }

    [Fact]
    public void Texto_libre_sigue_siendo_text()
    {
        var r = Parse("text", """{"text":"hola"}""");

        Assert.NotNull(r);
        Assert.Equal("text", r.MessageType);
        Assert.Equal("hola", r.Body);
    }

    [Theory]
    [InlineData("""{"type":"message-event","payload":{"id":"1","type":"delivered"}}""")]
    [InlineData("""{"payload":{}}""")]
    [InlineData("[]")]
    public void Acuses_y_formas_desconocidas_se_ignoran(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Null(GupshupWebhookParser.Parse(doc.RootElement));
    }
}

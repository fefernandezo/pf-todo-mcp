using Microsoft.Extensions.Options;
using PfTodoMcp.Auth;
using PfTodoMcp.Graph;
using PfTodoMcp.Options;
using PfTodoMcp.Tools;

namespace PfTodoMcp.Tests;

public sealed class UnitTests
{
    private static RedirectUriValidator Validator() => new(Microsoft.Extensions.Options.Options.Create(new TodoMcpOptions()));

    [Theory]
    [InlineData("https://claude.ai/api/mcp/auth_callback", true)]
    [InlineData("http://localhost:3118/callback", true)]
    [InlineData("http://127.0.0.1:61000/callback", true)]
    [InlineData("http://localhost/callback", true)]
    [InlineData("https://claude.ai/api/mcp/auth_callback/extra", false)]
    [InlineData("https://claude.ai.evil.com/api/mcp/auth_callback", false)]
    [InlineData("http://localhost:3118/otra", false)]
    [InlineData("http://localhost:3118/callback?x=1", false)]
    [InlineData("https://localhost:3118/callback", false)]
    [InlineData("http://evil.com/callback", false)]
    [InlineData("no es una url", false)]
    public void Valida_redirect_uris(string uri, bool expected) => Assert.Equal(expected, Validator().IsAllowed(uri));

    [Fact]
    public void Pkce_verifica_el_challenge_S256()
    {
        // Ejemplo del RFC 7636, apéndice B.
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.ChallengeS256(verifier));
        Assert.True(Pkce.Verify(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(Pkce.Verify("corto", Pkce.ChallengeS256("corto")));
    }

    [Fact]
    public void Fechas_de_Graph_se_llevan_a_hora_local()
    {
        var dates = new TodoDates("America/Santiago");
        Assert.Equal("Pacific SA Standard Time", dates.GraphZoneName);

        var local = dates.ToLocal(new GraphDateTimeTimeZone { DateTime = "2026-06-15T04:00:00.0000000", TimeZone = "UTC" });
        Assert.Equal(new DateTime(2026, 6, 15, 0, 0, 0), local); // invierno: UTC-4

        Assert.Throws<FormatException>(() => TodoDates.ParseDueDate("15-06-2026"));
        Assert.Equal(new DateTime(2026, 6, 15, 8, 5, 0), TodoDates.ParseReminder("2026-06-15 08:05"));
    }

    [Fact]
    public void Validador_de_opciones_exige_https_y_datos_de_Entra()
    {
        var result = new TodoMcpOptionsValidator().Validate(null, new TodoMcpOptions { PublicBaseUrl = "http://mi-app.com/x" });
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("https"));
        Assert.Contains(result.Failures!, f => f.Contains("ClientSecret"));

        var ok = new TodoMcpOptionsValidator().Validate(null, new TodoMcpOptions
        {
            PublicBaseUrl = "https://mi-app.azurewebsites.net",
            Entra = new() { TenantId = "t", ClientId = "c", ClientSecret = "s" },
        });
        Assert.True(ok.Succeeded, string.Join("; ", ok.Failures ?? []));
    }
}

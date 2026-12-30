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
    [InlineData("http://localhost:3118/other", false)]
    [InlineData("http://localhost:3118/callback?x=1", false)]
    [InlineData("https://localhost:3118/callback", false)]
    [InlineData("http://evil.com/callback", false)]
    [InlineData("not a url", false)]
    public void Validates_redirect_uris(string uri, bool expected) => Assert.Equal(expected, Validator().IsAllowed(uri));

    [Fact]
    public void Pkce_verifies_S256_challenge()
    {
        // Example from RFC 7636, appendix B.
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.ChallengeS256(verifier));
        Assert.True(Pkce.Verify(verifier, "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
        Assert.False(Pkce.Verify("short", Pkce.ChallengeS256("short")));
    }

    [Fact]
    public void Graph_dates_are_converted_to_local_time()
    {
        var dates = new TodoDates("America/Santiago");
        Assert.Equal("Pacific SA Standard Time", dates.GraphZoneName);

        var local = dates.ToLocal(new GraphDateTimeTimeZone { DateTime = "2026-06-15T04:00:00.0000000", TimeZone = "UTC" });
        Assert.Equal(new DateTime(2026, 6, 15, 0, 0, 0), local); // winter: UTC-4

        Assert.Throws<FormatException>(() => TodoDates.ParseDueDate("15-06-2026"));
        Assert.Equal(new DateTime(2026, 6, 15, 8, 5, 0), TodoDates.ParseReminder("2026-06-15 08:05"));
    }

    [Theory]
    // Written through Graph: To Do keeps the date and returns it at 00:00 UTC.
    [InlineData("2026-12-20T00:00:00.0000000", "UTC", "2026-12-20")]
    // Set in the To Do app from Santiago: local midnight converted to UTC (summer UTC-3, winter UTC-4).
    [InlineData("2026-12-20T03:00:00.0000000", "UTC", "2026-12-20")]
    [InlineData("2026-06-15T04:00:00.0000000", "UTC", "2026-06-15")]
    // Same midnight-UTC date returned in another zone (Prefer: outlook.timezone).
    [InlineData("2026-12-19T21:00:00", "Pacific SA Standard Time", "2026-12-20")]
    public void Graph_due_dates_are_read_as_calendar_dates(string dateTime, string timeZone, string expected)
    {
        var dates = new TodoDates("America/Santiago");
        var date = dates.ToLocalDate(new GraphDateTimeTimeZone { DateTime = dateTime, TimeZone = timeZone });
        Assert.Equal(DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), date);
    }

    [Fact]
    public void Options_validator_requires_https_and_Entra_settings()
    {
        var result = new TodoMcpOptionsValidator().Validate(null, new TodoMcpOptions { PublicBaseUrl = "http://my-app.com/x" });
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("https"));
        Assert.Contains(result.Failures!, f => f.Contains("ClientSecret"));

        var ok = new TodoMcpOptionsValidator().Validate(null, new TodoMcpOptions
        {
            PublicBaseUrl = "https://my-app.azurewebsites.net",
            Entra = new() { TenantId = "t", ClientId = "c", ClientSecret = "s" },
        });
        Assert.True(ok.Succeeded, string.Join("; ", ok.Failures ?? []));
    }
}

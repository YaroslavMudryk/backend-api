using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModeSync.Application;

namespace ModeSync.Tests.Integration.Api;

public sealed class ErrorsAndLoggingTests(PostgresFixture postgres) : IDisposable
{
    private readonly ApiFactory api = new(postgres)
    {
        TestEndpoints = app => app.Map("/_test", b => b.Run(context => throw (context.Request.Path.Value switch
        {
            "/validation" => new AppException(ErrorKind.Validation, "validation_failed", "Invalid", new Dictionary<string, string[]> { ["name"] = ["required"] }),
            "/not-found" => new AppException(ErrorKind.NotFound, "task_not_found"),
            "/forbidden" => new AppException(ErrorKind.Forbidden, "role_required"),
            "/conflict" => new DbUpdateConcurrencyException("stale"),
            "/log-email" => Log(context, "user owner@example.com token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.abc"),
            _ => new InvalidOperationException("secret internals at owner@example.com"),
        }))),
    };

    [Theory]
    [InlineData("/_test/validation", HttpStatusCode.UnprocessableEntity, "validation_failed")]
    [InlineData("/_test/not-found", HttpStatusCode.NotFound, "task_not_found")]
    [InlineData("/_test/forbidden", HttpStatusCode.Forbidden, "role_required")]
    [InlineData("/_test/conflict", HttpStatusCode.Conflict, "version_conflict")]
    [InlineData("/_test/crash", HttpStatusCode.InternalServerError, "internal_error")]
    [InlineData("/no-such-route", HttpStatusCode.NotFound, "not_found")]
    public async Task Errors_are_problem_details_with_error_code_and_correlation_id(string path, HttpStatusCode status, string errorCode)
    {
        var response = await api.CreateClient().GetAsync(path, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(errorCode, body.GetProperty("error_code").GetString());
        Assert.Equal(response.Headers.GetValues("X-Correlation-Id").Single(), body.GetProperty("correlation_id").GetString());
    }

    [Fact]
    public async Task Validation_error_lists_fields()
    {
        var response = await api.CreateClient().GetAsync("/_test/validation", TestContext.Current.CancellationToken);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.Equal("required", body.GetProperty("errors").GetProperty("name")[0].GetString());
    }

    [Fact]
    public async Task Unhandled_exception_returns_500_without_stack_or_message()
    {
        var response = await api.CreateClient().GetAsync("/_test/crash", TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("secret internals", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Client_correlation_id_is_echoed_and_found_in_request_log()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Correlation-Id", "client-corr-0001");

        var response = await client.GetAsync("/no-such-route", TestContext.Current.CancellationToken);

        Assert.Equal("client-corr-0001", response.Headers.GetValues("X-Correlation-Id").Single());
        var requestLog = Assert.Single(api.Logs.WithProperty("correlation_id", "client-corr-0001"), e => e.Properties.ContainsKey("Elapsed"));
        Assert.Equal("\"GET\"", requestLog.Properties["RequestMethod"].ToString());
        Assert.Equal("\"/no-such-route\"", requestLog.Properties["RequestPath"].ToString());
        Assert.Equal("404", requestLog.Properties["StatusCode"].ToString());
    }

    [Fact]
    public async Task Unsafe_client_correlation_id_is_replaced()
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Add("X-Correlation-Id", "bad id\" with spaces");

        var response = await client.GetAsync("/no-such-route", TestContext.Current.CancellationToken);

        Assert.Matches("^[0-9a-f]{32}$", response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Fact]
    public async Task Emails_and_tokens_are_masked_in_logs()
    {
        await api.CreateClient().GetAsync("/_test/log-email", TestContext.Current.CancellationToken);

        var rendered = api.Logs.Events.Select(e => string.Join(" ", e.Properties.Values)).ToList();
        Assert.Contains(rendered, r => r.Contains("o***@example.com", StringComparison.Ordinal));
        Assert.DoesNotContain(rendered, r => r.Contains("owner@example.com", StringComparison.Ordinal) || r.Contains("eyJ", StringComparison.Ordinal));
    }

    public void Dispose() => api.Dispose();

    private static Exception Log(HttpContext context, string value)
    {
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("test").LogInformation("Value {Value}", value);
        return new AppException(ErrorKind.NotFound, "logged");
    }
}

using System.Net;
using System.Text.Json;
using Inventory.Api.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Inventory.IntegrationTests;

public sealed class TransportContractTests
{
    [Theory]
    [InlineData("3")]
    [InlineData("0")]
    [InlineData("1.250")]
    [InlineData("0.000001")]
    [InlineData("-999999999999.999999")]
    public void DecimalStringsRoundTripExactly(string text)
    {
        var json = JsonSerializer.Serialize(text);
        var quantity = JsonSerializer.Deserialize<DecimalString>(json);
        Assert.Equal(json, JsonSerializer.Serialize(quantity));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("null")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    [InlineData("\"1e-6\"")]
    [InlineData("\" 1\"")]
    [InlineData("\"1 \"")]
    [InlineData("\"1\\n\"")]
    [InlineData("\"1,250\"")]
    [InlineData("\"1.0000001\"")]
    [InlineData("\"1.0000000\"")]
    [InlineData("\"1000000000000\"")]
    [InlineData("\"79228162514264337593543950336\"")]
    public void DecimalStringsRejectNumbersRoundingAndUnsupportedSyntax(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<DecimalString>(json));

    [Fact]
    public void DecimalResponsesRejectOutOfBoundsValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecimalString(1.0000001m));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecimalString(1000000000000m));
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("42", 42L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public void RevisionStringsRoundTripAsStrings(string text, long expected)
    {
        var value = JsonSerializer.Deserialize<RevisionString>(JsonSerializer.Serialize(text));
        Assert.Equal(expected, value.Value);
        Assert.Equal(JsonSerializer.Serialize(text), JsonSerializer.Serialize(value));
    }

    [Theory]
    [InlineData("42")]
    [InlineData("\"-1\"")]
    [InlineData("\"1.0\"")]
    [InlineData("\"1e0\"")]
    [InlineData("\"9223372036854775808\"")]
    [InlineData("\"01\"")]
    [InlineData("\"1\\n\"")]
    public void RevisionStringsRejectInvalidRepresentations(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<RevisionString>(json));

    [Fact]
    public void BusinessDatesAndRecordedUtcInstantsRemainDistinct()
    {
        Assert.True(TransportDates.TryParseBusinessDate("2028-02-29", out var date));
        Assert.Equal(new DateOnly(2028, 2, 29), date);
        Assert.False(TransportDates.TryParseBusinessDate("2026-02-29", out _));
        Assert.False(TransportDates.TryParseBusinessDate("2026-12-03T00:00:00Z", out _));
        Assert.True(TransportDates.TryParseUtcTimestamp("2026-12-03T18:30:00Z", out var instant));
        Assert.True(TransportDates.TryParseUtcTimestamp("2026-12-03T18:30:00.1234567Z", out var precise));
        Assert.Equal("2026-12-03T18:30:00Z", TransportDates.FormatUtcTimestamp(instant));
        Assert.Equal("2026-12-03T18:30:00.1234567Z", TransportDates.FormatUtcTimestamp(precise));
        Assert.False(TransportDates.TryParseUtcTimestamp("2026-12-03T18:30:00", out _));
        Assert.Equal(new DateOnly(2026, 12, 4), TransportDates.ColomboBusinessDate(instant));
        Assert.True(BusinessDateRange.TryParse("2026-12-03", "2026-12-03", out _));
        Assert.False(BusinessDateRange.TryParse("2026-12-04", "2026-12-03", out _));
        Assert.True(BusinessDateRange.TryParse(null, "2026-12-03", out _));
    }

    [Fact]
    public void ListQueriesDefaultAndValidateAllowlistedValues()
    {
        var query = Assert.IsType<ListQuery>(Parse([], out var errors));
        Assert.Empty(errors);
        Assert.Equal((1, 25, 0), (query.Page, query.PageSize, query.Offset));
        var bounded = Assert.IsType<ListQuery>(Parse(
            [("page", "1001"), ("pageSize", "100"), ("sort", "name"), ("direction", "desc"), ("active", "true")], out errors));
        Assert.Empty(errors);
        Assert.Equal(100_000, bounded.Offset);
        Assert.Equal(SortDirection.Descending, bounded.Direction);
        Assert.Equal("true", bounded.Filters["active"]);
        var json = JsonSerializer.Serialize(new PageResponse<DecimalString>([new(1.25m)], 1, 25, 1), JsonSerializerOptions.Web);
        Assert.Equal("{\"items\":[\"1.25\"],\"page\":1,\"pageSize\":25,\"totalCount\":1}", json);
    }

    [Theory]
    [InlineData("page", "0")]
    [InlineData("page", "-1")]
    [InlineData("page", "2147483647")]
    [InlineData("page", "2147483648")]
    [InlineData("page", "1002")]
    [InlineData("pageSize", "0")]
    [InlineData("pageSize", "101")]
    [InlineData("sort", "name desc")]
    [InlineData("direction", "random")]
    [InlineData("active", "anything")]
    [InlineData("privateField", "hidden")]
    public void ListQueriesRejectInvalidOrUnboundedFilters(string name, string value)
    {
        Assert.Null(Parse([(name, value), .. (name == "pageSize" ? [] : new[] { ("pageSize", "100") })], out var errors));
        Assert.Contains(errors, item => item.Code == ApiErrorCodes.InvalidRequest);
    }

    [Fact]
    public void ListQueriesRejectOverlongSearchAndDuplicateValues()
    {
        Assert.Null(Parse([("search", new string('x', 129))], out var errors));
        Assert.Contains(errors, item => item.Path == "search");
        var query = new QueryCollection(new Dictionary<string, StringValues> { ["page"] = new(new[] { "1", "2" }) });
        Assert.False(ListQuery.TryRead(query, Sorts, Filters, out _, out errors));
        Assert.NotEmpty(errors);
    }

    [Fact]
    public async Task UnexpectedAndBusinessErrorsUseSafeProblemDetails()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddInventoryProblemDetails();
        await using var app = builder.Build();
        app.UseInventoryProblemDetails();
        app.MapGet("/unexpected", IResult () => throw new InvalidOperationException("sensitive fixture internal diagnostic"));
        app.MapGet("/conflict", () => ApiProblems.Create(409, ApiErrorCodes.OperationKeyConflict, "Operation key conflict."));
        app.MapGet("/invalid", () => ApiProblems.Create(422, "validation.failed", "Check the submitted fields.",
            errors: [new("lines[0].quantity", "quantity.invalid", "Use an exact quantity.")]));
        app.MapGet("/unavailable", () => ApiProblems.ForStatus(503));
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html");

        foreach (var (path, status, code) in new[]
        {
            ("/unexpected", HttpStatusCode.InternalServerError, ApiErrorCodes.Unexpected),
            ("/conflict", HttpStatusCode.Conflict, ApiErrorCodes.OperationKeyConflict),
            ("/invalid", HttpStatusCode.UnprocessableEntity, "validation.failed"),
            ("/unavailable", HttpStatusCode.ServiceUnavailable, ApiErrorCodes.Unavailable)
        })
        {
            using var response = await client.GetAsync(path);
            var problem = await AuthenticationTests.ReadJsonAsync(response);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(code, problem.GetProperty("code").GetString());
            Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
            Assert.DoesNotContain("sensitive fixture", problem.GetRawText(), StringComparison.Ordinal);
            if (status == HttpStatusCode.UnprocessableEntity)
            {
                var issue = Assert.Single(problem.GetProperty("errors").EnumerateArray());
                Assert.Equal("lines[0].quantity", issue.GetProperty("path").GetString());
                Assert.Equal("quantity.invalid", issue.GetProperty("code").GetString());
            }
        }
    }

    private static readonly HashSet<string> Sorts = new(StringComparer.Ordinal) { "name" };
    private static readonly Dictionary<string, Func<string, bool>> Filters = new(StringComparer.Ordinal)
    {
        ["active"] = value => value is "true" or "false"
    };

    private static ListQuery? Parse((string Name, string Value)[] values, out IReadOnlyList<ApiFieldError> errors)
    {
        ListQuery.TryRead(new QueryCollection(values.ToDictionary(item => item.Name, item => new StringValues(item.Value))),
            Sorts, Filters, out var result, out errors);
        return result;
    }
}

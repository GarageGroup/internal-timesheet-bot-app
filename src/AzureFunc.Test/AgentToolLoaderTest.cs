using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentToolLoaderTest
{
    private const string Specification =
        """
        {
          "openapi": "3.0.1",
          "info": { "title": "Timesheet API", "version": "1.0" },
          "servers": [ { "url": "https://untrusted.example/" } ],
          "paths": {
            "/timesheets": {
              "get": {
                "operationId": "GetTimesheets",
                "summary": "Returns time entries of the current user",
                "parameters": [
                  { "name": "dateFrom", "in": "query", "required": true, "schema": { "type": "string" } }
                ],
                "responses": { "200": { "description": "OK" } }
              },
              "post": {
                "operationId": "CreateTimesheet",
                "summary": "Creates a time entry",
                "requestBody": {
                  "content": {
                    "application/json": {
                      "schema": {
                        "type": "object",
                        "properties": { "duration": { "type": "number" } }
                      }
                    }
                  }
                },
                "responses": { "200": { "description": "OK" } }
              }
            }
          }
        }
        """;

    private static readonly AgentUserContext User = new(TelegramUserId: 15, TelegramChatId: 27);

    [Fact]
    public static async Task LoadAsync_OpenApiTool_ExpectFunctionCallsApiWithUserTokenAndConfiguredBaseAddress()
    {
        var handler = CreateHandler();
        var tokenProvider = new FakeAgentUserTokenProvider("user-token");
        var loader = CreateLoader(handler, tokenProvider, CreateTool());

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        var plugin = Assert.Single(toolSet.Plugins);
        Assert.Equal("Timesheet", plugin.Name);
        Assert.Equal(["CreateTimesheet", "GetTimesheets"], plugin.Select(static function => function.Name).Order());

        var result = await plugin["GetTimesheets"].InvokeAsync(
            new Kernel(),
            new() { ["dateFrom"] = "2026-11-23" },
            TestContext.Current.CancellationToken);

        Assert.Contains("Call with Albert", result.ToString());
        Assert.Equal([(User, "api://timesheet")], tokenProvider.Requests);

        var specificationRequest = handler.Requests[0];
        Assert.Equal("https://apim.example/swagger/swagger.json", specificationRequest.Uri.AbsoluteUri);
        Assert.Equal("specification-key", specificationRequest.SubscriptionKey);
        Assert.Null(specificationRequest.Authorization);

        var apiRequest = handler.Requests[1];
        Assert.Equal("GET", apiRequest.Method, ignoreCase: true);
        Assert.Equal("https://apim.example/timesheet/timesheets?dateFrom=2026-11-23", apiRequest.Uri.AbsoluteUri);
        Assert.Equal("Bearer user-token", apiRequest.Authorization);
        Assert.Equal("subscription-key", apiRequest.SubscriptionKey);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, "ShortenedDay")]
    [InlineData(HttpStatusCode.NotFound, "The production calendar has no data for this date (404).")]
    public static async Task LoadAsync_ProductionCalendar_ExpectSingleEmbeddedRead(HttpStatusCode status, string expected)
    {
        const string operation = "get-production-calendar-day";
        var handler = new FakeHttpMessageHandler(_ => status is HttpStatusCode.OK
            ? FakeHttpMessageHandler.Json(
                """{"date":"2027-04-30","country":"RU","isWorkingDay":true,"dayType":"ShortenedDay","comment":"Synthetic comment"}""")
            : FakeHttpMessageHandler.Json("""{"error":"Missing day"}""", status));
        var tokenProvider = new FakeAgentUserTokenProvider("unused-token");
        var loader = CreateLoader(handler, tokenProvider, new("ProductionCalendar", AgentToolType.OpenApi, null)
        {
            UseEmbeddedProductionCalendarSpecification = true,
            BaseAddress = new("https://apim.example/production-calendar/"),
            SubscriptionKey = "calendar-test-key",
            IsOptional = true
        });

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        var plugin = Assert.Single(toolSet.Plugins);
        var function = Assert.Single(plugin);
        Assert.Equal(operation, function.Name);
        Assert.Empty(handler.Requests);

        var kernel = new Kernel();
        kernel.Plugins.Add(plugin);
        var filter = new AgentToolInvocationFilter(
            new HashSet<string> { AgentToolInvocationFilter.GetKey(plugin.Name, operation) },
            new HashSet<string>(),
            new AgentEntityCache(),
            User.TelegramUserId,
            NullLogger.Instance);
        var context = new AutoFunctionInvocationContext(
            kernel, function, new FunctionResult(function), new ChatHistory(), new(AuthorRole.Assistant, string.Empty))
        {
            Arguments = new() { ["country"] = "RU", ["date"] = "2027-04-30" },
            FunctionCount = 1
        };

        await filter.OnAutoFunctionInvocationAsync(
            context,
            async invocation => invocation.Result = await function.InvokeAsync(
                kernel, invocation.Arguments, TestContext.Current.CancellationToken));

        Assert.Contains(expected, context.Result.ToString());
        Assert.Empty(tokenProvider.Requests);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, new HttpMethod(request.Method));
        Assert.Equal("https://apim.example/production-calendar/RU/2027-04-30", request.Uri.AbsoluteUri);
        Assert.Equal("calendar-test-key", request.SubscriptionKey);
        Assert.Null(request.Authorization);
    }

    [Fact]
    public static async Task LoadAsync_AllowedOperationsAreSpecified_ExpectOnlyAllowedFunctions()
    {
        var loader = CreateLoader(
            CreateHandler(),
            new FakeAgentUserTokenProvider("user-token"),
            CreateTool() with { AllowedOperations = ["gettimesheets"] });

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        Assert.Equal(["GetTimesheets"], Assert.Single(toolSet.Plugins).Select(static function => function.Name));
    }

    [Fact]
    public static async Task LoadAsync_ExcludedOperationsAreSpecified_ExpectAllOtherFunctions()
    {
        var loader = CreateLoader(
            CreateHandler(),
            new FakeAgentUserTokenProvider("user-token"),
            CreateTool() with { ExcludedOperations = ["CREATETIMESHEET"] });

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        Assert.Equal(["GetTimesheets"], Assert.Single(toolSet.Plugins).Select(static function => function.Name));
    }

    [Fact]
    public static async Task LoadAsync_OperationIsAllowedAndExcluded_ExpectExclusionWins()
    {
        var loader = CreateLoader(
            CreateHandler(),
            new FakeAgentUserTokenProvider("user-token"),
            CreateTool() with { AllowedOperations = ["GetTimesheets", "CreateTimesheet"], ExcludedOperations = ["CreateTimesheet"] });

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        Assert.Equal(["GetTimesheets"], Assert.Single(toolSet.Plugins).Select(static function => function.Name));
    }

    [Fact]
    public static async Task LoadAsync_UserHasNoToken_ExpectNotSignedInExceptionAndNoApiCalls()
    {
        var handler = CreateHandler();
        var loader = CreateLoader(handler, new FakeAgentUserTokenProvider(accessToken: null), CreateTool());

        var exception = await Assert.ThrowsAsync<AgentUserNotSignedInException>(
            async () => await loader.LoadAsync(User, TestContext.Current.CancellationToken));

        Assert.Equal("api://timesheet", exception.Audience);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public static async Task LoadAsync_AudienceIsNotSpecified_ExpectNoTokenIsRequestedOrSent()
    {
        var handler = CreateHandler();
        var tokenProvider = new FakeAgentUserTokenProvider("user-token");
        var loader = CreateLoader(handler, tokenProvider, CreateTool() with { Audience = null });

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        _ = await toolSet.Plugins[0]["GetTimesheets"].InvokeAsync(
            new Kernel(),
            new() { ["dateFrom"] = "2026-11-23" },
            TestContext.Current.CancellationToken);

        Assert.Empty(tokenProvider.Requests);
        Assert.Null(handler.Requests[^1].Authorization);
    }

    [Fact]
    public static async Task LoadAsync_CalledTwice_ExpectSpecificationIsLoadedOnce()
    {
        var handler = CreateHandler();
        var loader = CreateLoader(handler, new FakeAgentUserTokenProvider("user-token"), CreateTool());

        await using var first = await loader.LoadAsync(User, TestContext.Current.CancellationToken);
        await using var second = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        _ = Assert.Single(handler.Requests);
    }

    [Fact]
    public static async Task LoadAsync_OptionalMcpServerIsDown_ExpectOtherToolsAreLoaded()
    {
        var handler = CreateHandler();
        var calendar = new AgentToolOption("Calendar", AgentToolType.Mcp, new("https://down.example/mcp")) { IsOptional = true };

        var loader = new AgentToolLoader([CreateTool(), calendar], handler, new FakeAgentUserTokenProvider("user-token"), NullLoggerFactory.Instance);
        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        Assert.Equal("Timesheet", Assert.Single(toolSet.Plugins).Name);
    }

    [Fact]
    public static async Task LoadAsync_OptionalToolWithoutToken_ExpectToolIsSkippedWithoutSignInRequest()
    {
        var handler = CreateHandler();
        var calendar = CreateTool() with { Name = "Calendar", IsOptional = true };

        var loader = new AgentToolLoader([calendar], handler, new FakeAgentUserTokenProvider(accessToken: null), NullLoggerFactory.Instance);
        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        Assert.Empty(toolSet.Plugins);
    }

    [Fact]
    public static async Task LoadAsync_RequiredMcpServerIsDown_ExpectException()
    {
        var handler = CreateHandler();
        var calendar = new AgentToolOption("Calendar", AgentToolType.Mcp, new("https://down.example/mcp"));

        var loader = new AgentToolLoader([calendar], handler, new FakeAgentUserTokenProvider("user-token"), NullLoggerFactory.Instance);

        _ = await Assert.ThrowsAnyAsync<Exception>(async () => await loader.LoadAsync(User, TestContext.Current.CancellationToken));
    }

    private static AgentToolLoader CreateLoader(
        FakeHttpMessageHandler handler, FakeAgentUserTokenProvider tokenProvider, AgentToolOption tool)
        =>
        new([tool], handler, tokenProvider, NullLoggerFactory.Instance);

    private static AgentToolOption CreateTool()
        =>
        new("Timesheet", AgentToolType.OpenApi, new("https://apim.example/swagger/swagger.json"))
        {
            BaseAddress = new("https://apim.example/timesheet/"),
            Audience = "api://timesheet",
            SubscriptionKey = "subscription-key",
            SpecificationSubscriptionKey = "specification-key"
        };

    private static FakeHttpMessageHandler CreateHandler()
        =>
        new(
            static request => request.RequestUri!.AbsolutePath.EndsWith("swagger.json", StringComparison.Ordinal)
                ? FakeHttpMessageHandler.Json(Specification)
                : request.RequestUri.Host is "apim.example"
                    ? FakeHttpMessageHandler.Json("""[{"project":"Presales (MS)","description":"Call with Albert"}]""")
                    : new HttpResponseMessage(HttpStatusCode.BadGateway));
}

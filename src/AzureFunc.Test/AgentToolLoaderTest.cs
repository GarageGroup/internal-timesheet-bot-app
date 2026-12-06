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
    public static async Task LoadAsync_ProductionCalendar_ExpectDayReadWithSubscriptionKeyOnly(HttpStatusCode status, string expected)
    {
        const string operation = "get-production-calendar-day";
        var handler = CreateProductionCalendarHandler(status);
        var tokenProvider = new FakeAgentUserTokenProvider("unused-token");
        var loader = CreateLoader(handler, tokenProvider, CreateProductionCalendarTool());

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        // The specification also has the operations that rewrite a year and return the specification itself
        var plugin = Assert.Single(toolSet.Plugins);
        Assert.Equal(
            ["get-production-calendar-day", "get-production-calendar-days"],
            plugin.Select(static function => function.Name).Order());

        var specificationRequest = Assert.Single(handler.Requests);
        Assert.Equal("https://apim.example/production-calendar/swagger.json", specificationRequest.Uri.AbsoluteUri);
        Assert.Equal("calendar-test-key", specificationRequest.SubscriptionKey);
        Assert.Null(specificationRequest.Authorization);

        var function = plugin[operation];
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
        Assert.Equal(2, handler.Requests.Count);
        var request = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, new HttpMethod(request.Method));
        Assert.Equal("https://apim.example/production-calendar/RU/2027-04-30", request.Uri.AbsoluteUri);
        Assert.Equal("calendar-test-key", request.SubscriptionKey);
        Assert.Null(request.Authorization);
    }

    [Fact]
    public static async Task LoadAsync_ProductionCalendar_ExpectPeriodRead()
    {
        var handler = CreateProductionCalendarHandler(HttpStatusCode.OK);
        var tokenProvider = new FakeAgentUserTokenProvider("unused-token");
        var loader = CreateLoader(handler, tokenProvider, CreateProductionCalendarTool());

        await using var toolSet = await loader.LoadAsync(User, TestContext.Current.CancellationToken);

        var result = await Assert.Single(toolSet.Plugins)["get-production-calendar-days"].InvokeAsync(
            new Kernel(),
            new() { ["country"] = "RU", ["dateFrom"] = "2027-04-30", ["dateTo"] = "2027-05-01" },
            TestContext.Current.CancellationToken);

        Assert.Contains("Synthetic holiday", result.ToString());
        Assert.Empty(tokenProvider.Requests);
        Assert.Equal(2, handler.Requests.Count);
        var request = handler.Requests[1];
        Assert.Equal(HttpMethod.Get, new HttpMethod(request.Method));
        Assert.Equal("https://apim.example/production-calendar/RU/2027-04-30/2027-05-01", request.Uri.AbsoluteUri);
        Assert.Equal("calendar-test-key", request.SubscriptionKey);
        Assert.Null(request.Authorization);
    }

    private static AgentToolOption CreateProductionCalendarTool()
        =>
        new("ProductionCalendar", AgentToolType.OpenApi, new("https://apim.example/production-calendar/swagger.json"))
        {
            BaseAddress = new("https://apim.example/production-calendar/"),
            SubscriptionKey = "calendar-test-key",
            SpecificationSubscriptionKey = "calendar-test-key",
            AllowedOperations = ["get-production-calendar-day", "get-production-calendar-days"],
            NoConfirmationOperations = ["get-production-calendar-day", "get-production-calendar-days"],
            IsOptional = true
        };

    private static FakeHttpMessageHandler CreateProductionCalendarHandler(HttpStatusCode dayStatus)
        =>
        new(request => request.RequestUri?.AbsolutePath switch
        {
            "/production-calendar/swagger.json" => FakeHttpMessageHandler.Json(ProductionCalendarSpecification),
            "/production-calendar/RU/2027-04-30" when dayStatus is HttpStatusCode.OK => FakeHttpMessageHandler.Json(
                """{"date":"2027-04-30","country":"RU","isWorkingDay":true,"dayType":"ShortenedDay","comment":"Synthetic comment"}"""),
            "/production-calendar/RU/2027-04-30" => FakeHttpMessageHandler.Json("""{"error":"Missing day"}""", dayStatus),
            "/production-calendar/RU/2027-04-30/2027-05-01" => FakeHttpMessageHandler.Json(
                """
                {
                  "country": "RU", "dateFrom": "2027-04-30", "dateTo": "2027-05-01",
                  "days": [
                    { "date": "2027-04-30", "country": "RU", "isWorkingDay": true, "dayType": "ShortenedDay", "comment": "Synthetic comment" },
                    { "date": "2027-05-01", "country": "RU", "isWorkingDay": false, "dayType": "Holiday", "comment": "Synthetic holiday" }
                  ]
                }
                """),
            _ => new(HttpStatusCode.NotFound)
        });

    // The operations of the production calendar API as its specification describes them, without the schemas
    private const string ProductionCalendarSpecification =
        """
        {
          "openapi": "3.0.3",
          "info": { "title": "Production Calendar", "version": "1.1.0" },
          "paths": {
            "/{country}/{date}": {
              "get": {
                "operationId": "get-production-calendar-day",
                "summary": "Get production calendar day",
                "parameters": [
                  { "name": "country", "in": "path", "required": true, "schema": { "type": "string" } },
                  { "name": "date", "in": "path", "required": true, "schema": { "type": "string", "format": "date" } }
                ],
                "responses": { "200": { "description": "OK" }, "404": { "description": "Not found" } }
              }
            },
            "/{country}/{dateFrom}/{dateTo}": {
              "get": {
                "operationId": "get-production-calendar-days",
                "summary": "Get production calendar days of a period",
                "parameters": [
                  { "name": "country", "in": "path", "required": true, "schema": { "type": "string" } },
                  { "name": "dateFrom", "in": "path", "required": true, "schema": { "type": "string", "format": "date" } },
                  { "name": "dateTo", "in": "path", "required": true, "schema": { "type": "string", "format": "date" } }
                ],
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/swagger.json": {
              "get": {
                "operationId": "get-production-calendar-swagger",
                "summary": "Get OpenAPI specification",
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/initialize": {
              "post": {
                "operationId": "initialize-production-calendar",
                "summary": "Initialize production calendar",
                "requestBody": {
                  "content": {
                    "application/json": {
                      "schema": { "type": "object", "properties": { "country": { "type": "string" }, "year": { "type": "integer" } } }
                    }
                  }
                },
                "responses": { "200": { "description": "OK" } }
              }
            }
          }
        }
        """;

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

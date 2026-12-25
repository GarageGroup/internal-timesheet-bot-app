using System;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.SemanticKernel;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static partial class AgentToolLoaderTest
{
    private const string EmployeeSpecification =
        """
        {
          "openapi": "3.0.1", "info": { "title": "Synthetic", "version": "1" },
          "paths": {
            "/searchUsers": { "post": {
              "operationId": "search-users", "x-required-roles": ["Timesheet.Manager"],
              "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": {
                "searchText": {"type": "string"},
                "skip": {"type": "integer", "format": "int32", "nullable": true},
                "top": {"type": "integer", "format": "int32", "nullable": true}
              } } } } },
              "responses": { "200": { "description": "OK" } }
            } },
            "/getTimesheetsByUsers": { "post": {
              "operationId": "get-timesheets-by-users", "x-required-roles": ["Timesheet.Manager"],
              "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": {
                "userIds": {"type": "array", "items": {"type": "string", "format": "uuid"}},
                "dateFrom": {"type": "string", "format": "date"},
                "dateTo": {"type": "string", "format": "date"}
              } } } } },
              "responses": { "200": { "description": "OK" } }
            } },
            "/getPtoRequests": { "post": {
              "operationId": "get-pto-requests", "x-required-roles": ["Timesheet.Manager"],
              "requestBody": { "content": { "application/json": { "schema": { "type": "object", "properties": {
                "dateFrom": {"type": "string", "format": "date"},
                "dateTo": {"type": "string", "format": "date"}
              } } } } },
              "responses": { "200": { "description": "OK" } }
            } }
          }
        }
        """;

    [Fact]
    public static async Task LoadAsync_FiftyOneEmployees_ExpectTwoBatchesAndOneLeaveRequest()
    {
        var ids = Enumerable.Range(1, 51).Select(static _ => Guid.NewGuid()).ToArray();
        var pages = 0;
        var batches = 0;
        var handler = new FakeHttpMessageHandler(request => request.RequestUri?.AbsolutePath switch
        {
            "/swagger/swagger.json" => FakeHttpMessageHandler.Json(EmployeeSpecification),
            "/swagger/production-calendar/swagger.json" => FakeHttpMessageHandler.Json(ProductionCalendarSpecification),
            "/timesheet/searchUsers" => FakeHttpMessageHandler.Json(JsonSerializer.Serialize(new
            {
                users = ids.Skip(pages++ * 50).Take(50).Select(static id => new { userId = id, timesheetType = "Hourly" }),
                nextSkip = pages is 1 ? 50 : (int?)null
            })),
            "/production-calendar/RU/2027-04-30/2027-04-30" => FakeHttpMessageHandler.Json(
                """{"days":[{"date":"2027-04-30","isWorkingDay":true}]}"""),
            "/timesheet/getPtoRequests" => FakeHttpMessageHandler.Json("""{"requests":[]}"""),
            "/timesheet/getTimesheetsByUsers" => FakeHttpMessageHandler.Json(JsonSerializer.Serialize(new
            {
                users = ids.Skip(batches++ * 50).Take(50).Select(static id => new { userId = id, timesheets = Array.Empty<object>() })
            })),
            _ => new(HttpStatusCode.NotFound)
        });
        var tool = CreateTool() with { NoConfirmationOperations = ["search-users", "get-timesheets-by-users", "get-pto-requests"] };
        var loader = new AgentToolLoader([tool, CreateProductionCalendarTool()], handler, new RoleTokenProvider(), NullLoggerFactory.Instance);
        var token = TestContext.Current.CancellationToken;
        await using var loaded = await loader.LoadAsync(User, token);
        var plugin = Assert.Single(loaded.Plugins, static item => item.Name == AgentEmployeeSummaryPlugin.PluginName);
        var result = await plugin[AgentEmployeeSummaryPlugin.FunctionName].InvokeAsync(
            new Kernel(), new() { ["dateFrom"] = "2027-04-30", ["dateTo"] = "2027-04-30" }, token);

        using var document = JsonDocument.Parse(result.ToString());
        Assert.Equal(51, document.RootElement.GetProperty("employees").GetArrayLength());
        Assert.Equal(2, pages);
        Assert.Equal(2, batches);
        Assert.Single(handler.Requests, static item => item.Uri.AbsolutePath == "/timesheet/getPtoRequests");
        var searches = handler.Requests.Where(static item => item.Uri.AbsolutePath == "/timesheet/searchUsers").ToArray();
        using var second = JsonDocument.Parse(searches[1].Body);
        Assert.Equal(50, second.RootElement.GetProperty("skip").GetInt32());
        var requests = handler.Requests.Where(static item => item.Uri.AbsolutePath == "/timesheet/getTimesheetsByUsers");
        Assert.Equal(ids, requests.SelectMany(static item => JsonSerializer.Deserialize<JsonElement>(item.Body)
            .GetProperty("userIds").EnumerateArray().Select(static id => id.GetGuid())));
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("missing employee")]
    [InlineData("missing date")]
    [InlineData("failed PTO")]
    [InlineData("duplicate page")]
    public static async Task LoadAsync_EmployeeSummary_ExpectCompleteManagerDataOnly(string scenario)
    {
        const string first = "00000000-0000-0000-0000-000000000001";
        const string second = "00000000-0000-0000-0000-000000000002";
        var pages = 0;
        var handler = new FakeHttpMessageHandler(request => request.RequestUri?.AbsolutePath switch
        {
            "/swagger/swagger.json" => FakeHttpMessageHandler.Json(EmployeeSpecification),
            "/swagger/production-calendar/swagger.json" => FakeHttpMessageHandler.Json(ProductionCalendarSpecification),
            "/timesheet/searchUsers" when ++pages is 1 || scenario == "duplicate page" => FakeHttpMessageHandler.Json(
                $$"""{"users":[{"userId":"{{first}}","fullName":"A","timesheetType":"Hourly"}],"nextSkip":1}"""),
            "/timesheet/searchUsers" => FakeHttpMessageHandler.Json(
                $$"""
                {"users":[{"userId":"{{second}}","fullName":"B","timesheetType":"Hourly"},
                  {"userId":"00000000-0000-0000-0000-000000000003","email":"unknown@example.org"},
                  {"userId":"00000000-0000-0000-0000-000000000004","timesheetType":"Proportional"}]}
                """),
            "/production-calendar/RU/2027-04-30/2027-05-01" => FakeHttpMessageHandler.Json(scenario == "missing date"
                ? """{"days":[{"date":"2027-04-30","isWorkingDay":true}]}"""
                : """{"days":[{"date":"2027-04-30","isWorkingDay":true},{"date":"2027-05-01","isWorkingDay":false}]}"""),
            "/timesheet/getPtoRequests" => FakeHttpMessageHandler.Json(scenario == "failed PTO"
                ? """{"isSuccess":false,"requests":[]}"""
                : $$"""
                  {"requests":[{"userId":"{{second}}","startDate":"2027-04-29","endDate":"2027-04-30",
                    "type":"DayOff","durationType":"HalfDay"}]}
                  """),
            "/timesheet/getTimesheetsByUsers" => FakeHttpMessageHandler.Json(scenario == "missing employee"
                ? $$"""{"users":[{"userId":"{{second}}","timesheets":[]}]}"""
                : $$"""
                  {"users":[{"userId":"{{second}}","timesheets":[]},{"userId":"{{first}}","timesheets":[
                    {"date":"2027-04-30","duration":1.5,"isActive":true},{"date":"2027-04-30","duration":2,"isActive":true},
                    {"date":"2027-04-30","duration":8,"isActive":false}]}]}
                  """),
            _ => new(HttpStatusCode.NotFound)
        });
        var tool = CreateTool() with { NoConfirmationOperations = ["search-users", "get-timesheets-by-users", "get-pto-requests"] };
        var loader = new AgentToolLoader([tool, CreateProductionCalendarTool()], handler, new RoleTokenProvider(), NullLoggerFactory.Instance);
        var token = TestContext.Current.CancellationToken;
        await using var manager = await loader.LoadAsync(User, token);
        await using var employee = await loader.LoadAsync(new(16, 16), token);
        Assert.DoesNotContain(employee.Plugins, static item => item.Name == AgentEmployeeSummaryPlugin.PluginName);
        var plugin = Assert.Single(manager.Plugins, static item => item.Name == AgentEmployeeSummaryPlugin.PluginName);
        var function = plugin[AgentEmployeeSummaryPlugin.FunctionName];
        Assert.False(AgentToolInvocationFilter.RequiresConfirmation(new System.Collections.Generic.HashSet<string>(), plugin.Name, function.Name));
        var args = new KernelArguments { ["dateFrom"] = "2027-04-30", ["dateTo"] = "2027-05-01", ["timesheetType"] = "Hourly" };
        if (scenario is not "complete")
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await function.InvokeAsync(new Kernel(), args, token));
            Assert.Contains("Incomplete data", error.Message);

            return;
        }

        var result = await function.InvokeAsync(new Kernel(), args, token);
        using var document = JsonDocument.Parse(result.ToString());
        var root = document.RootElement;
        Assert.Equal(4, root.GetProperty("activeCount").GetInt32());
        Assert.Equal(2, root.GetProperty("checkedCount").GetInt32());
        Assert.Equal(1, root.GetProperty("proportionalCount").GetInt32());
        Assert.Equal("unknown@example.org", root.GetProperty("withoutType")[0].GetProperty("email").GetString());
        Assert.Equal("2027-04-30", Assert.Single(root.GetProperty("workingDates").EnumerateArray()).GetString());
        var users = root.GetProperty("employees");
        Assert.Equal(3.5m, users[0].GetProperty("timesheets")[0].GetProperty("hours").GetDecimal());
        Assert.Empty(users[1].GetProperty("timesheets").EnumerateArray());
        var absence = Assert.Single(users[1].GetProperty("absences").EnumerateArray());
        Assert.Equal("HalfDay", absence.GetProperty("durationType").GetString());
        Assert.False(absence.TryGetProperty("status", out _));
        Assert.False(absence.TryGetProperty("isActive", out _));
        Assert.False(absence.TryGetProperty("hasBeenApproved", out _));
        Assert.Equal(2, pages);
        var batch = Assert.Single(handler.Requests, static item => item.Uri.AbsolutePath.EndsWith("/getTimesheetsByUsers", StringComparison.Ordinal));
        using var body = JsonDocument.Parse(batch.Body);
        Assert.Equal([first, second], body.RootElement.GetProperty("userIds").EnumerateArray().Select(static id => id.GetString()));
        var pto = Assert.Single(handler.Requests, static item => item.Uri.AbsolutePath.EndsWith("/getPtoRequests", StringComparison.Ordinal));
        Assert.DoesNotContain("userId", pto.Body);
    }
}

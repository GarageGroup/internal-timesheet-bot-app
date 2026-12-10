using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// These tests run the real Semantic Kernel OpenAI connector against a fake model endpoint and a fake Timesheet API,
// so they cover the whole loop: the model requests tools, the bot executes or captures them
public static class AgentActionFlowTest
{
    private const string ProjectId = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65";

    private const string Specification =
        """
        {
          "openapi": "3.0.1",
          "info": { "title": "Timesheet API", "version": "1.0" },
          "paths": {
            "/searchProjects": {
              "post": {
                "operationId": "search-projects",
                "summary": "Search for projects",
                "requestBody": { "content": { "application/json": { "schema": {
                  "type": "object", "properties": { "searchText": { "type": "string" } } } } } },
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/getTimesheets": {
              "post": {
                "operationId": "get-timesheets",
                "summary": "Get time entries of a period",
                "requestBody": { "content": { "application/json": { "schema": {
                  "type": "object", "properties": {
                    "dateFrom": { "type": "string", "format": "date" },
                    "dateTo": { "type": "string", "format": "date" } } } } } },
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/getProjects": {
              "post": {
                "operationId": "get-projects",
                "summary": "Get projects",
                "parameters": [ { "name": "top", "in": "query", "required": false, "schema": { "type": "integer", "format": "int32" } } ],
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/updateProfile": {
              "post": {
                "operationId": "update-profile",
                "summary": "Update profile",
                "requestBody": { "content": { "application/json": { "schema": {
                  "type": "object", "properties": { "languageCode": { "type": "string", "enum": ["en", "ru"] } } } } } },
                "responses": { "200": { "description": "OK" } }
              }
            },
            "/createTimesheet": {
              "post": {
                "operationId": "create-timesheet",
                "summary": "Creates a new timesheet entry",
                "requestBody": { "content": { "application/json": { "schema": {
                  "type": "object",
                  "properties": {
                    "date": { "type": "string", "format": "date" },
                    "project": { "type": "object", "properties": {
                      "id": { "type": "string", "format": "uuid" },
                      "type": { "type": "string", "enum": ["Opportunity", "Lead", "Incident", "Project"] } } },
                    "duration": { "type": "number" },
                    "description": { "type": "string" } } } } } },
                "responses": { "200": { "description": "OK" } }
              }
            }
          }
        }
        """;

    private const string CreateArguments =
        $$"""{"date":"2026-11-27","id":"{{ProjectId}}","type":"Project","duration":2,"description":"#Test"}""";

    private const string TimesheetsJson =
        """
        {"timesheets":[
          {"id":"27a82cb6-ee49-45a1-a623-75f9304ed001","projectType":"Project","projectName":"Corp meetings","duration":0.5,"description":"#BoardWeekly","date":"2026-11-26"},
          {"id":"27a82cb6-ee49-45a1-a623-75f9304ed002","projectType":"Lead","projectName":"R&D <new>","duration":0.5,"description":"#SyncYakovleva","date":"2026-11-26"},
          {"id":"27a82cb6-ee49-45a1-a623-75f9304ed003","projectType":"Project","projectName":"X5","duration":6,"date":"2026-11-27"}]}
        """;

    private static readonly AgentUserContext User = new(TelegramUserId: 15, TelegramChatId: 27);

    [Fact]
    public static async Task SendAsync_ModelRequestsReadThenWriteTool_ExpectReadIsExecutedAndWriteIsOnlyPrepared()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"E2E"}"""),
            ToolCall("Timesheet-create-timesheet", CreateArguments));

        var reply = await context.Service.SendAsync(new(User, "спиши 2 часа на E2E", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, reply.Text);
        Assert.NotNull(reply.Action);
        var call = Assert.Single(reply.Action.Calls);
        Assert.Equal("Timesheet", call.ToolName);
        Assert.Equal("create-timesheet", call.FunctionName);

        // The project name comes from the API response of the previous tool call, not from the model
        Assert.Equal(
            [
                new("date", "2026-11-27"),
                new("id", ProjectId, "E2E Role test"),
                new("type", "Project"),
                new("duration", "2"),
                new("description", "#Test")
            ],
            call.Arguments);

        // The model was not called again after the action had been captured
        Assert.Equal(2, context.Model.Requests.Count);

        // Only the read operation reached the API
        Assert.Equal(["/timesheet/searchProjects"], context.ApiPaths);
        Assert.Equal("""{"searchText":"E2E"}""", context.Api.Requests[^1].Body);

        Assert.Same(reply.Action, Assert.Single(context.Actions.Actions.Values));
        Assert.Contains("have not been executed", Assert.Single(context.History.Turns).AssistantText);
    }

    [Fact]
    public static async Task SendAsync_ModelTakesProjectIdFromHistoryAfterRestart_ExpectProjectNameFromEntityStore()
    {
        var beforeRestart = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"E2E"}"""),
            ToolCall("Timesheet-create-timesheet", CreateArguments));

        _ = await beforeRestart.Service.SendAsync(new(User, "спиши 2 часа на E2E", "ru"), TestContext.Current.CancellationToken);

        // The model does not search for the project again: it has the identifier in the stored conversation
        var afterRestart = new FlowContext(beforeRestart.EntityStore, ToolCall("Timesheet-create-timesheet", CreateArguments));

        var reply = await afterRestart.Service.SendAsync(new(User, "и ещё 2 часа туда же", "ru"), TestContext.Current.CancellationToken);

        Assert.NotNull(reply.Action);
        Assert.Contains(new AgentActionArgument("id", ProjectId, "E2E Role test"), Assert.Single(reply.Action.Calls).Arguments);

        Assert.Empty(afterRestart.ApiPaths);

        // Only the identifier is looked for in the store, not the date or the comment
        Assert.Equal([ProjectId], afterRestart.EntityStore.RequestedIds);
    }

    [Fact]
    public static async Task SendAsync_EntityStoreFails_ExpectActionIsPreparedWithNameFromMemory()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"E2E"}"""),
            ToolCall("Timesheet-create-timesheet", CreateArguments));

        context.EntityStore.IsFailing = true;

        var reply = await context.Service.SendAsync(new(User, "спиши 2 часа на E2E", "ru"), TestContext.Current.CancellationToken);

        Assert.NotNull(reply.Action);
        Assert.Contains(new AgentActionArgument("id", ProjectId, "E2E Role test"), Assert.Single(reply.Action.Calls).Arguments);
    }

    [Fact]
    public static async Task ConfirmActionAsync_PreparedAction_ExpectApiIsCalledOnceWithCapturedArguments()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-create-timesheet", CreateArguments),
            Text("<b>Списание создано</b>"));

        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);
        var actionId = prepared.Action!.Id;

        var outcome = await context.Service.ConfirmActionAsync(User, actionId, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        Assert.Equal("<b>Списание создано</b>", outcome.Reply?.Text);
        Assert.Null(outcome.Reply?.Action);

        Assert.Equal(["/timesheet/createTimesheet"], context.ApiPaths);
        Assert.Equal("Bearer user-token", context.Api.Requests[^1].Authorization);

        using var body = JsonDocument.Parse(context.Api.Requests[^1].Body);
        Assert.Equal("2026-11-27", body.RootElement.GetProperty("date").GetString());
        Assert.Equal(ProjectId, body.RootElement.GetProperty("project").GetProperty("id").GetString());
        Assert.Equal("Project", body.RootElement.GetProperty("project").GetProperty("type").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("duration").GetDecimal());
        Assert.Equal("#Test", body.RootElement.GetProperty("description").GetString());

        // The model is told the result of the executed action
        Assert.Contains("has confirmed the prepared actions", context.Model.Requests[^1].Body);
        Assert.Contains("isSuccess", context.Model.Requests[^1].Body);

        // The action cannot be executed twice
        var second = await context.Service.ConfirmActionAsync(User, actionId, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.NotFound, second.Status);
        _ = Assert.Single(context.ApiPaths);
    }

    [Fact]
    public static async Task FindPendingActionIdAsync_PreparedAction_ExpectItsIdentifierUntilItIsProcessed()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-create-timesheet", CreateArguments),
            Text("<b>Списание создано</b>"));

        Assert.Null(await context.Service.FindPendingActionIdAsync(User, TestContext.Current.CancellationToken));

        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal(prepared.Action!.Id, await context.Service.FindPendingActionIdAsync(User, TestContext.Current.CancellationToken));

        // The action of another user is not visible
        Assert.Null(await context.Service.FindPendingActionIdAsync(new(User.TelegramUserId + 1, 27), TestContext.Current.CancellationToken));

        _ = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Null(await context.Service.FindPendingActionIdAsync(User, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task SendAsync_UserSendsAnotherMessageInsteadOfConfirming_ExpectPreparedActionIsCancelledAndModelIsToldSo()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-create-timesheet", CreateArguments),
            Text("Сегодня суббота."));

        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);
        var reply = await context.Service.SendAsync(new(User, "какой сегодня день?", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("Сегодня суббота.", reply.Text);
        Assert.Null(reply.Action);

        // The action cannot be confirmed later: its buttons are removed by the answer
        Assert.Empty(context.Actions.Actions);
        Assert.Null(await context.Service.FindPendingActionIdAsync(User, TestContext.Current.CancellationToken));

        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);
        Assert.Equal(AgentActionStatus.NotFound, outcome.Status);

        // Nothing has been created, and the model knows that the action was cancelled
        Assert.DoesNotContain("/timesheet/createTimesheet", context.ApiPaths);
        Assert.Contains("has sent another message instead of confirming", context.Model.Requests[^1].Body);
    }

    [Fact]
    public static async Task ConfirmActionAsync_ApiFails_ExpectFailedStatusAndModelIsToldAboutTheError()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-create-timesheet", CreateArguments),
            Text("Не удалось создать списание."));

        context.ApiStatusCode = System.Net.HttpStatusCode.BadRequest;

        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);
        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Failed, outcome.Status);
        Assert.Equal("Не удалось создать списание.", outcome.Reply?.Text);
        Assert.Contains("NOT executed. Error:", context.Model.Requests[^1].Body);
    }

    [Fact]
    public static async Task SendAsync_ModelRequestsSeveralWriteToolsAtOnce_ExpectAllArePreparedAsOneAction()
    {
        var context = new FlowContext(
            ToolCalls(
                ("Timesheet-search-projects", """{"searchText":"E2E"}"""),
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-23")),
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-24")),
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-25"))));

        var reply = await context.Service.SendAsync(new(User, "спиши по 2 часа с пн по ср", "ru"), TestContext.Current.CancellationToken);

        Assert.NotNull(reply.Action);
        Assert.Equal(
            ["2026-11-23", "2026-11-24", "2026-11-25"],
            reply.Action.Calls.Select(static call => call.Arguments.Single(static argument => argument.Name is "date").Value));

        // One model request, one stored action, and only the read operation reached the API
        _ = Assert.Single(context.Model.Requests);
        Assert.Same(reply.Action, Assert.Single(context.Actions.Actions.Values));
        Assert.Equal(["/timesheet/searchProjects"], context.ApiPaths);
    }

    [Fact]
    public static async Task ConfirmActionAsync_OneOfSeveralCallsFails_ExpectTheRestAreExecutedAndModelIsToldEachResult()
    {
        var context = new FlowContext(
            ToolCalls(
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-23")),
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-24")),
                ("Timesheet-create-timesheet", CreateArgumentsFor("2026-11-25"))),
            Text("Выполнено 2 из 3."));

        context.FailingBodyText = "2026-11-24";

        var prepared = await context.Service.SendAsync(new(User, "спиши по 2 часа с пн по ср", "ru"), TestContext.Current.CancellationToken);
        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.PartiallySucceeded, outcome.Status);
        Assert.Equal("Выполнено 2 из 3.", outcome.Reply?.Text);

        // Every call reached the API exactly once, the failed one included
        Assert.Equal(3, context.ApiPaths.Length);
        Assert.All(context.ApiPaths, static path => Assert.Equal("/timesheet/createTimesheet", path));

        using var modelRequest = JsonDocument.Parse(context.Model.Requests[^1].Body);
        var eventText = modelRequest.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").ToString();

        Assert.Equal(2, eventText.Split("— EXECUTED.").Length - 1);
        Assert.Equal(1, eventText.Split("— NOT executed.").Length - 1);
        Assert.Contains("2 of 3 actions have been executed", eventText);

        // The whole action is processed: it cannot be confirmed again
        var second = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "ru", TestContext.Current.CancellationToken);
        Assert.Equal(AgentActionStatus.NotFound, second.Status);
        Assert.Equal(3, context.ApiPaths.Length);
    }

    [Fact]
    public static async Task ConfirmActionAsync_ManyCalls_ExpectOnlyFewRunAtOnceAndAllAreExecuted()
    {
        const int callCount = 9;

        var context = new FlowContext(
            ToolCalls([.. Enumerable.Range(1, callCount).Select(static day => ("Timesheet-create-timesheet", CreateArgumentsFor($"2026-11-{day:00}")))]),
            Text("Готово."));

        var sync = new object();
        var runningCount = 0;
        var maxRunningCount = 0;

        // The service is slow, so the calls sent at once overlap
        context.Api.BeforeRespondAsync = async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("createTimesheet", StringComparison.Ordinal) is false)
            {
                return;
            }

            lock (sync)
            {
                runningCount++;
                maxRunningCount = Math.Max(maxRunningCount, runningCount);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);

            lock (sync)
            {
                runningCount--;
            }
        };

        var prepared = await context.Service.SendAsync(new(User, "спиши по 2 часа за девять дней", "ru"), TestContext.Current.CancellationToken);
        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        Assert.Equal(callCount, context.ApiPaths.Length);
        Assert.Equal(AgentChatService.MaxParallelCalls, maxRunningCount);
    }

    [Fact]
    public static async Task SendAsync_ModelRequestsTooManyWriteTools_ExpectNothingIsPreparedAndModelExplains()
    {
        var calls = Enumerable.Range(0, AgentToolInvocationFilter.MaxCapturedCalls + 1)
            .Select(static index => ("Timesheet-create-timesheet", CreateArgumentsFor(new DateOnly(2026, 10, 1).AddDays(index).ToString("yyyy-MM-dd"))))
            .ToArray();

        var context = new FlowContext(ToolCalls(calls), Text("Слишком много действий за раз."));

        var reply = await context.Service.SendAsync(new(User, "спиши на весь месяц", "ru"), TestContext.Current.CancellationToken);

        Assert.Null(reply.Action);
        Assert.Equal("Слишком много действий за раз.", reply.Text);
        Assert.Empty(context.Actions.Actions);
        Assert.Empty(context.ApiPaths);
        Assert.Contains("NONE of them has been prepared", context.Model.Requests[^1].Body);
    }

    private const string CallsAsText =
        "Подготовлены действия (выполнятся после подтверждения одной кнопкой): 'create-timesheet' с аргументами " + CreateArguments + ".";

    [Fact]
    public static async Task SendAsync_ModelWritesCallsAsTextThenCallsFunction_ExpectActionIsPrepared()
    {
        var context = new FlowContext(Text(CallsAsText), ToolCall("Timesheet-create-timesheet", CreateArguments));

        var reply = await context.Service.SendAsync(new(User, "1", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal(string.Empty, reply.Text);
        Assert.Equal("create-timesheet", Assert.Single(reply.Action!.Calls).FunctionName);
        Assert.Equal(2, context.Model.Requests.Count);
        Assert.Contains("NOTHING has been prepared", context.Model.Requests[^1].Body);
        Assert.Empty(context.ApiPaths);
    }

    [Fact]
    public static async Task SendAsync_ModelWritesCallsAsTextTwice_ExpectFailureAndTextIsNotShown()
    {
        var context = new FlowContext(Text(CallsAsText), Text(CallsAsText));

        _ = await Assert.ThrowsAsync<AgentChatException>(
            async () => await context.Service.SendAsync(new(User, "1", "ru"), TestContext.Current.CancellationToken));

        Assert.Empty(context.Actions.Actions);
        Assert.Empty(context.History.Turns);
        Assert.Empty(context.ApiPaths);
    }

    [Fact]
    public static async Task SendAsync_ImageWithComment_ExpectModelGetsImageAndHistoryKeepsNote()
    {
        var context = new FlowContext(Text("На скриншоте две встречи."));
        var image = new AgentChatImage(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png");

        var reply = await context.Service.SendAsync(
            new(User, "спиши по скриншоту", "ru") { Image = image }, TestContext.Current.CancellationToken);

        Assert.Equal("На скриншоте две встречи.", reply.Text);

        var body = Assert.Single(context.Model.Requests).Body;
        Assert.Contains("data:image/png;base64,iVBORw==", body);
        Assert.Contains(AgentChatService.ImageNotePrefix + "спиши по скриншоту", body);

        Assert.Equal(AgentChatService.ImageNotePrefix + "спиши по скриншоту", Assert.Single(context.History.Turns).UserText);
    }

    [Fact]
    public static async Task SendAsync_ImageWithoutComment_ExpectNoteAsText()
    {
        var context = new FlowContext(Text("Что сделать по этому скриншоту?"));

        _ = await context.Service.SendAsync(
            new(User, string.Empty, "ru") { Image = new(new byte[] { 1 }, "image/jpeg") }, TestContext.Current.CancellationToken);

        Assert.Equal(AgentChatService.ImageWithoutCommentText, Assert.Single(context.History.Turns).UserText);
    }

    [Fact]
    public static async Task SendAsync_ModelAnswersWithJsonWithoutFunctionName_ExpectTextIsShownAsItIs()
    {
        var context = new FlowContext(Text("""Пример: {"a":1}"""));

        var reply = await context.Service.SendAsync(new(User, "покажи пример", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("""Пример: {"a":1}""", reply.Text);
        Assert.Single(context.Model.Requests);
    }

    [Fact]
    public static async Task ConfirmActionAsync_ActionIsExpiredOrBelongsToAnotherUser_ExpectNotFoundAndNoApiCall()
    {
        var context = new FlowContext(ToolCall("Timesheet-create-timesheet", CreateArguments));
        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);

        var foreign = await context.Service.ConfirmActionAsync(
            new(TelegramUserId: 99, TelegramChatId: 27), prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);

        context.Time.Now = context.Time.Now.AddMinutes(10);
        var expired = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.NotFound, foreign.Status);
        Assert.Equal(AgentActionStatus.NotFound, expired.Status);
        Assert.Empty(context.ApiPaths);
    }

    [Fact]
    public static async Task CancelActionAsync_PreparedAction_ExpectActionIsRemovedAndApiIsNotCalled()
    {
        var context = new FlowContext(ToolCall("Timesheet-create-timesheet", CreateArguments));
        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);

        var outcome = await context.Service.CancelActionAsync(User, prepared.Action!.Id, TestContext.Current.CancellationToken);
        var confirmed = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Cancelled, outcome.Status);
        Assert.Equal(AgentActionStatus.NotFound, confirmed.Status);
        Assert.Empty(context.ApiPaths);
        Assert.Contains("has cancelled the prepared actions", context.History.Turns[^1].UserText);
    }

    [Theory]
    [InlineData("Timesheet.create-timesheet", "Timesheet", "create-timesheet", false)]
    [InlineData("timesheet.CREATE-timesheet", "Timesheet", "create-timesheet", false)]
    [InlineData("Timesheet.*", "Timesheet", "create-timesheet", false)]
    [InlineData("Timesheet.search-projects", "Timesheet", "create-timesheet", true)]
    [InlineData("Docs.*", "Timesheet", "create-timesheet", true)]
    [InlineData("", "Timesheet", "create-timesheet", true)]
    public static void RequiresConfirmation_ExpectConfirmationUnlessFunctionOrWholeToolIsListed(
        string listed, string toolName, string functionName, bool expected)
    {
        var noConfirmationFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (listed.Length > 0)
        {
            _ = noConfirmationFunctions.Add(listed);
        }

        Assert.Equal(expected, AgentToolInvocationFilter.RequiresConfirmation(noConfirmationFunctions, toolName, functionName));
    }

    [Fact]
    public static async Task SendAsync_OperationDoesNotRequireConfirmation_ExpectItIsExecutedImmediately()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"E2E"}"""),
            Text("Найден проект <code>E2E Role test</code>"));

        var reply = await context.Service.SendAsync(new(User, "найди проект E2E", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("Найден проект <code>E2E Role test</code>", reply.Text);
        Assert.Null(reply.Action);
        Assert.Equal(["/timesheet/searchProjects"], context.ApiPaths);
        Assert.Empty(context.Actions.Actions);
    }

    [Fact]
    public static async Task SendAsync_ModelChangesUserLanguage_ExpectItIsExecutedImmediatelyAndSettingsChangeIsReported()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-update-profile", """{"languageCode":"ru"}"""),
            Text("Язык общения изменён на русский."));

        var reply = await context.Service.SendAsync(new(User, "поменяй на русский", "en"), TestContext.Current.CancellationToken);

        Assert.Equal("Язык общения изменён на русский.", reply.Text);
        Assert.Null(reply.Action);
        Assert.True(reply.UserSettingsChanged);

        Assert.Equal(["/timesheet/updateProfile"], context.ApiPaths);
        Assert.Equal("""{"languageCode":"ru"}""", context.Api.Requests[^1].Body);
    }

    [Fact]
    public static async Task SendAsync_ModelOnlyReadsData_ExpectSettingsChangeIsNotReported()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"E2E"}"""),
            Text("Найден проект."));

        var reply = await context.Service.SendAsync(new(User, "найди проект", "ru"), TestContext.Current.CancellationToken);

        Assert.False(reply.UserSettingsChanged);
    }

    [Fact]
    public static async Task SendAsync_ModelLosesTimeEntriesInItsAnswer_ExpectAnswerAndHistoryHaveEntriesOfTheApi()
    {
        // The model has lost an entry of one day and the whole other day
        var context = new FlowContext(
            ToolCall("Timesheet-get-timesheets", """{"dateFrom":"2026-11-23","dateTo":"2026-11-29"}"""),
            Text(
                "<h3>Списания за период</h3>\n<timesheets from=\"2026-11-23\" to=\"2026-11-29\">\n<day date=\"2026-11-26\">\n" +
                "<entry hours=\"0.5\" type=\"Проект\"><project>Corp meetings</project><comment>#BoardWeekly</comment></entry>\n" +
                "</day>\n</timesheets>"));

        var reply = await context.Service.SendAsync(new(User, "списания за неделю", "ru"), TestContext.Current.CancellationToken);

        const string expected =
            "<h3>Списания за период</h3>\n<timesheets from=\"2026-11-23\" to=\"2026-11-29\">\n" +
            "<day date=\"2026-11-26\">\n" +
            "<entry hours=\"0.5\" type=\"Project\"><project>Corp meetings</project><comment>#BoardWeekly</comment></entry>\n" +
            "<entry hours=\"0.5\" type=\"Lead\"><project>R&amp;D &lt;new&gt;</project><comment>#SyncYakovleva</comment></entry>\n" +
            "</day>\n" +
            "<day date=\"2026-11-27\">\n" +
            "<entry hours=\"6\" type=\"Project\"><project>X5</project></entry>\n" +
            "</day>\n</timesheets>";

        Assert.Equal(expected, reply.Text);
        Assert.Equal(expected, Assert.Single(context.History.Turns).AssistantText);
    }

    [Theory]
    [InlineData("""{"isSuccess":true,"projects":[]}""", true)]
    [InlineData("""{"projects":null}""", true)]
    [InlineData("{}", true)]
    [InlineData("[]", true)]
    [InlineData("", true)]
    [InlineData("""{"title":"about:blank","status":403}""", false)]
    [InlineData("""{"projects":[{"id":"839bb7ea-6e1f-4ba0-a5fb-a63769a20e65","name":"E2E Role test","type":"Project"}]}""", false)]
    public static async Task SendAsync_SearchResultOfAnyForm_ExpectProjectsOfTheUserAreAddedOnlyToAnEmptyOne(string searchJson, bool expected)
    {
        var context = new FlowContext(ToolCall("Timesheet-search-projects", """{"searchText":"Herding"}"""), Text("Ответ."))
        {
            SearchProjectsJson = searchJson,
            UserProjectsJson = UserProjectsJson
        };

        _ = await context.Service.SendAsync(new(User, "найди проект Herding", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal(expected, context.ApiPaths.Contains("/timesheet/getProjects"));
        Assert.Equal(expected, context.Model.Requests[1].Body.Contains("Hyrding.Version 1", StringComparison.Ordinal));
    }

    [Fact]
    public static async Task SendAsync_SearchFindsNoProjects_ExpectModelGetsProjectsOfTheUserWithTheEmptyResult()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"Herding"}"""),
            ToolCalls(
                ("Timesheet-search-projects", """{"searchText":"Хердинг"}"""),
                ("Timesheet-create-timesheet", $$"""{"date":"2026-11-27","id":"{{HyrdingId}}","type":"Project","duration":2,"description":"#Test"}""")))
        {
            SearchProjectsJson = EmptySearchJson,
            UserProjectsJson = UserProjectsJson
        };

        var reply = await context.Service.SendAsync(new(User, "спиши 2 часа на Хердинг", "ru"), TestContext.Current.CancellationToken);

        // The projects of the user are requested once per turn, with the largest list
        Assert.Equal(["/timesheet/searchProjects", "/timesheet/getProjects", "/timesheet/searchProjects"], context.ApiPaths);
        Assert.Equal("?top=50", context.Api.Requests.Single(static request => request.Uri.AbsolutePath.EndsWith("getProjects", StringComparison.Ordinal)).Uri.Query);

        var secondRequest = context.Model.Requests[1].Body;
        Assert.Contains("Note of the bot", secondRequest, StringComparison.Ordinal);
        Assert.Contains("Hyrding.Version 1", secondRequest, StringComparison.Ordinal);

        // A project taken from the added list is shown by its name in the prepared action
        Assert.NotNull(reply.Action);
        Assert.Contains(new AgentActionArgument("id", HyrdingId, "Hyrding.Version 1"), Assert.Single(reply.Action.Calls).Arguments);
    }

    [Fact]
    public static async Task SendAsync_SearchFindsNoProjectsAndProjectsOfTheUserFail_ExpectModelGetsTheEmptyResultAsItIs()
    {
        var context = new FlowContext(
            ToolCall("Timesheet-search-projects", """{"searchText":"Herding"}"""),
            Text("Проект не найден."))
        {
            SearchProjectsJson = EmptySearchJson,
            UserProjectsStatusCode = System.Net.HttpStatusCode.InternalServerError
        };

        var reply = await context.Service.SendAsync(new(User, "найди проект Herding", "ru"), TestContext.Current.CancellationToken);

        Assert.Equal("Проект не найден.", reply.Text);
        Assert.DoesNotContain("Note of the bot", context.Model.Requests[1].Body, StringComparison.Ordinal);
    }

    private const string HyrdingId = "5d2f1c7e-8a41-4c0b-9a57-3f6f2f0f4b11";

    private const string EmptySearchJson = """{"isSuccess":true,"projects":[]}""";

    private const string UserProjectsJson =
        $$"""{"projects":[{"id":"{{HyrdingId}}","name":"Hyrding.Version 1","type":"Project"},{"id":"{{ProjectId}}","name":"E2E Role test","type":"Project"}]}""";

    [Theory]
    [InlineData("{}", "?top=20")]
    [InlineData("""{"top":5}""", "?top=5")]
    [InlineData("""{"top":500}""", "?top=50")]
    [InlineData("""{"top":0}""", "?top=20")]
    public static async Task SendAsync_ModelRequestsProjects_ExpectApiIsAlwaysCalledWithLimit(string arguments, string expectedQuery)
    {
        var context = new FlowContext(ToolCall("Timesheet-get-projects", arguments), Text("Ваши проекты."));

        _ = await context.Service.SendAsync(new(User, "мои проекты", "ru"), TestContext.Current.CancellationToken);

        var request = context.Api.Requests[^1];
        Assert.Equal("/timesheet/getProjects", request.Uri.AbsolutePath);
        Assert.Equal(expectedQuery, request.Uri.Query);
    }

    [Theory]
    [InlineData(
        """{"type":null,"title":"about:blank","status":400,"detail":"The period 26_10 (2026-10-01 - 2026-10-31) is closed: time entries of 2026-10-15 cannot be created or changed."}""",
        "The service has rejected the request with the status 400. Reason: The period 26_10 (2026-10-01 - 2026-10-31) is closed: time entries of 2026-10-15 cannot be created or changed.")]
    [InlineData(
        """{"title":"about:blank","status":400,"detail":"Time cannot be logged for a future date: 2026-12-05."}""",
        "The service has rejected the request with the status 400. Reason: Time cannot be logged for a future date: 2026-12-05.")]
    [InlineData("Some plain text", "The service has rejected the request with the status 400. Reason: Some plain text")]
    public static async Task ConfirmActionAsync_ApiRejectsTheRequest_ExpectModelIsToldTheReasonOfTheService(string responseBody, string expectedError)
    {
        var context = new FlowContext(
            ToolCall("Timesheet-create-timesheet", CreateArguments), Text("Период закрыт, списание создать нельзя."));

        var prepared = await context.Service.SendAsync(new(User, "спиши 2 часа", "ru"), TestContext.Current.CancellationToken);

        context.ApiStatusCode = System.Net.HttpStatusCode.BadRequest;
        context.ApiFailureBody = responseBody;

        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "ru", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Failed, outcome.Status);
        Assert.Equal("Период закрыт, списание создать нельзя.", outcome.Reply?.Text);

        using var modelRequest = JsonDocument.Parse(context.Model.Requests[^1].Body);
        var eventText = modelRequest.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString();

        Assert.Contains("NOT executed. Error: " + expectedError, eventText);
    }

    [Fact]
    public static async Task SendAsync_ModelSavesUserRule_ExpectRuleIsSavedOnlyAfterConfirmationAndThenGetsIntoPrompt()
    {
        const string rule = "For the GG-Hyrding Exec Meeting log the time to Hyrding with the comment #ExecMeeting";

        var context = new FlowContext(
            ToolCall("Rules-save-user-rule", JsonSerializer.Serialize(new { rule })),
            Text("Saved"));

        var prepared = await context.Service.SendAsync(new(User, "remember it", "en"), TestContext.Current.CancellationToken);

        var call = Assert.Single(prepared.Action!.Calls);
        Assert.Equal("save-user-rule", call.FunctionName);
        Assert.Equal([new("rule", rule)], call.Arguments);

        Assert.Empty(context.Rules.Rules);
        Assert.Contains("нет сохранённых правил", ReadSystemPrompt(context.Model.Requests[0].Body));

        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "en", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);

        var (userId, saved) = Assert.Single(context.Rules.Rules);
        Assert.Equal(User.TelegramUserId, userId);
        Assert.Equal(rule, saved.Text);

        // The saved rule goes after the system prompt
        var prompt = ReadSystemPrompt(context.Model.Requests[^1].Body);
        Assert.StartsWith("system prompt", prompt);
        Assert.EndsWith($"- [{saved.Id}] {rule}", prompt);
    }

    [Fact]
    public static async Task SendAsync_AnotherUserHasRules_ExpectTheyAreNotInPrompt()
    {
        var context = new FlowContext(Text("Hello"));
        context.Rules.Rules.Add((User.TelegramUserId + 1, new("0123456789abcdef0123456789abcdef", "Rule of another user", default)));

        _ = await context.Service.SendAsync(new(User, "hello", "en"), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("Rule of another user", ReadSystemPrompt(context.Model.Requests[0].Body));
    }

    [Fact]
    public static async Task SendAsync_ModelDeletesUserRule_ExpectPreviewShowsStoredTextAndRuleIsDeletedAfterConfirmation()
    {
        const string ruleId = "0123456789abcdef0123456789abcdef";

        var context = new FlowContext(
            ToolCall("Rules-delete-user-rule", JsonSerializer.Serialize(new { ruleId })),
            Text("Deleted"));

        context.Rules.Rules.Add((User.TelegramUserId, new(ruleId, "Use #Exec for the Exec meeting", default)));

        var prepared = await context.Service.SendAsync(new(User, "forget it", "en"), TestContext.Current.CancellationToken);

        // The text of the rule comes from the storage, not from the model
        Assert.Equal([new("ruleId", ruleId, "Use #Exec for the Exec meeting")], Assert.Single(prepared.Action!.Calls).Arguments);
        _ = Assert.Single(context.Rules.Rules);

        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action.Id, "en", TestContext.Current.CancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        Assert.Empty(context.Rules.Rules);
    }

    [Fact]
    public static async Task SendAsync_ScheduleIsDisabled_ExpectNoScheduleFunctionsOrPromptSection()
    {
        var context = new FlowContext(Text("Hello"));

        _ = await context.Service.SendAsync(new(User, "hello", "en"), TestContext.Current.CancellationToken);

        using var request = JsonDocument.Parse(Assert.Single(context.Model.Requests).Body);
        var functions = request.RootElement.GetProperty("tools").EnumerateArray()
            .Select(static tool => tool.GetProperty("function").GetProperty("name").GetString()!);
        Assert.Contains("Rules-save-user-rule", functions);
        Assert.DoesNotContain(functions, static name => name.StartsWith("Schedule-", StringComparison.Ordinal));
        Assert.DoesNotContain("Запросы по расписанию", ReadSystemPrompt(Assert.Single(context.Model.Requests).Body));
    }

    [Fact]
    public static async Task SendAsync_ScheduleIsEnabled_ExpectSchedulePromptSectionWithoutMarkers()
    {
        var context = new FlowContext(new InMemoryAgentEntityStore(), new InMemoryAgentScheduledRequestStore(), Text("Hello"));

        _ = await context.Service.SendAsync(new(User, "hello", "en"), TestContext.Current.CancellationToken);

        var prompt = ReadSystemPrompt(Assert.Single(context.Model.Requests).Body);
        Assert.Contains("## Запросы по расписанию", prompt);
        Assert.DoesNotContain("[[Schedule:", prompt);
    }

    [Theory]
    [InlineData("Europe/Moscow", null, "Europe/Moscow", "Moscow")]
    [InlineData("UnknownZone", null, "UTC", "UTC")]
    [InlineData("Europe/Moscow", "Europe/Berlin", "Europe/Berlin", "Berlin")]
    public static async Task SendAsync_ModelCreatesScheduledRequest_ExpectWriteOnlyAfterConfirmation(
        string cachedZone, string? timeZone, string expectedZone, string expectedZoneLabel)
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var entityStore = new InMemoryAgentEntityStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await entityStore.SaveAsync(User.TelegramUserId, [new(AgentEntityCache.UserTimeZoneKey, new(cachedZone))], cancellationToken);

        var arguments = JsonSerializer.Serialize(
            new { text = "Send my agenda", kind = "Weekly", time = "16:30", daysOfWeek = new[] { "Friday" }, timeZone },
            new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        var context = new FlowContext(entityStore, store, ToolCall("Schedule-create-scheduled-request", arguments), Text("Scheduled"));

        var request = "Send my agenda every Friday at 16:30" + (timeZone is null ? string.Empty : $" in {timeZone}");
        var prepared = await context.Service.SendAsync(new(User, request, "en"), cancellationToken);
        var action = Assert.IsType<AgentPendingAction>(prepared.Action);
        var call = Assert.Single(action.Calls);
        Assert.Contains(new AgentActionArgument("requestText", "Send my agenda"), call.Arguments);
        Assert.Contains(new AgentActionArgument("scheduleZone", expectedZone), call.Arguments);
        var factory = new ResourceManagerStringLocalizerFactory(
            Options.Create(new LocalizationOptions { ResourcesPath = "Resources" }), NullLoggerFactory.Instance);
        var localizer = factory.Create(AgentToolActionResource.BaseName, typeof(AgentToolActionPreview).Assembly.GetName().Name!);
        var (rich, _) = AgentToolActionPreview.Build(action, localizer, "en");
        Assert.Contains($">{expectedZoneLabel}</td>", rich);
        Assert.Empty(await store.GetAsync(User.TelegramUserId, cancellationToken));

        var outcome = await context.Service.ConfirmActionAsync(User, action.Id, "en", cancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        var stored = Assert.Single(await store.GetAsync(User.TelegramUserId, cancellationToken));
        Assert.Equal("Send my agenda", stored.Text);
        Assert.Equal([DayOfWeek.Friday], stored.Schedule.DaysOfWeek);
        Assert.Equal(expectedZone, stored.Schedule.TimeZoneId);
    }

    [Fact]
    public static async Task SendAsync_ModelCreatesScheduledRequestWithTimeOnly_ExpectOnceTaskTodayAfterConfirmation()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        var context = new FlowContext(
            new InMemoryAgentEntityStore(), store,
            ToolCall("Schedule-create-scheduled-request", """{"text":"Send my agenda","time":"16:30"}"""), Text("Scheduled"));

        var prepared = await context.Service.SendAsync(new(User, "Send my agenda at 16:30", "en"), cancellationToken);

        var action = Assert.IsType<AgentPendingAction>(prepared.Action);
        var call = Assert.Single(action.Calls);
        Assert.Contains(new AgentActionArgument("scheduleKind", "once"), call.Arguments);
        Assert.Contains(new AgentActionArgument("scheduleDate", "2026-11-27"), call.Arguments);

        var outcome = await context.Service.ConfirmActionAsync(User, action.Id, "en", cancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        var request = Assert.Single(await store.GetAsync(User.TelegramUserId, cancellationToken));
        Assert.Equal(AgentScheduleKind.Once, request.Schedule.Kind);
        Assert.Equal(new DateOnly(2026, 11, 27), request.Schedule.Date);
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 16, 30, 0, TimeSpan.Zero), request.NextRunAt);
    }

    [Fact]
    public static async Task SendAsync_ModelCreatesScheduledRequestForPassedTime_ExpectNoCardAndReasonForModel()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        var context = new FlowContext(
            new InMemoryAgentEntityStore(), store,
            ToolCall("Schedule-create-scheduled-request", """{"text":"Send my agenda","time":"11:30"}"""), Text("This time has passed"));

        var reply = await context.Service.SendAsync(new(User, "Send my agenda at 11:30", "en"), cancellationToken);

        Assert.Null(reply.Action);
        Assert.Equal("This time has passed", reply.Text);
        Assert.Contains("It is 2026-11-27 12:00 now in UTC", context.Model.Requests[^1].Body);
        Assert.Empty(await store.GetAsync(User.TelegramUserId, cancellationToken));
    }

    [Fact]
    public static async Task SendAsync_ModelUpdatesScheduledRequest_ExpectOldValuesOnCardAndChangeOnlyAfterConfirmation()
    {
        var store = new InMemoryAgentScheduledRequestStore();
        var cancellationToken = TestContext.Current.CancellationToken;
        await store.AddAsync(
            new("request1", User.TelegramUserId, User.TelegramChatId, "Send my agenda",
                new(AgentScheduleKind.Once, new(16, 30), "UTC") { Date = new(2026, 11, 28) }, DateTimeOffset.UnixEpoch)
            {
                NextRunAt = new DateTimeOffset(2026, 11, 28, 16, 30, 0, TimeSpan.Zero)
            },
            cancellationToken);

        var context = new FlowContext(
            new InMemoryAgentEntityStore(), store,
            ToolCall("Schedule-update-scheduled-request", """{"requestId":"request1","time":"18:00","date":"2026-11-27"}"""), Text("Changed"));

        var prepared = await context.Service.SendAsync(new(User, "Move the request to 18:00 today", "en"), cancellationToken);

        var call = Assert.Single(Assert.IsType<AgentPendingAction>(prepared.Action).Calls);
        var reference = Assert.Single(call.Arguments, static argument => argument.Details is not null);
        Assert.Contains(new AgentActionArgument("scheduleTime", "16:30"), reference.Details!);
        Assert.Contains(new AgentActionArgument("scheduleTime", "18:00"), call.Arguments);
        Assert.Contains(new AgentActionArgument("scheduleDate", "2026-11-27"), call.Arguments);
        Assert.Equal(new TimeOnly(16, 30), Assert.Single(await store.GetAsync(User.TelegramUserId, cancellationToken)).Schedule.Time);

        var outcome = await context.Service.ConfirmActionAsync(User, prepared.Action!.Id, "en", cancellationToken);

        Assert.Equal(AgentActionStatus.Succeeded, outcome.Status);
        var request = Assert.Single(await store.GetAsync(User.TelegramUserId, cancellationToken));
        Assert.Equal("request1", request.Id);
        Assert.Equal(new TimeOnly(18, 0), request.Schedule.Time);
        Assert.Equal(new DateOnly(2026, 11, 27), request.Schedule.Date);
        Assert.Equal(new DateTimeOffset(2026, 11, 27, 18, 0, 0, TimeSpan.Zero), request.NextRunAt);
    }

    [Fact]
    public static async Task SendAsync_ModelListsScheduledRequests_ExpectNoConfirmation()
    {
        var context = new FlowContext(new InMemoryAgentEntityStore(), new InMemoryAgentScheduledRequestStore(),
            ToolCall("Schedule-list-scheduled-requests", "{}"), Text("There are no scheduled requests."));

        var reply = await context.Service.SendAsync(new(User, "List my scheduled requests", "en"), TestContext.Current.CancellationToken);

        Assert.Null(reply.Action);
        Assert.Equal("There are no scheduled requests.", reply.Text);
    }

    private static string ReadSystemPrompt(string requestBody)
    {
        using var document = JsonDocument.Parse(requestBody);
        var message = document.RootElement.GetProperty("messages")[0];

        Assert.Equal("system", message.GetProperty("role").GetString());
        return message.GetProperty("content").GetString()!;
    }

    private static string ToolCall(string name, string arguments)
        =>
        ToolCalls((name, arguments));

    private static string CreateArgumentsFor(string date)
        =>
        CreateArguments.Replace("2026-11-27", date, StringComparison.Ordinal);

    // One model answer with several tool calls
    private static string ToolCalls(params (string Name, string Arguments)[] calls)
        =>
        JsonSerializer.Serialize(
            new
            {
                id = "chatcmpl-1",
                @object = "chat.completion",
                created = 1,
                model = "gpt-test",
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        finish_reason = "tool_calls",
                        message = new
                        {
                            role = "assistant",
                            content = (string?)null,
                            tool_calls = calls
                                .Select(static call => new
                                {
                                    id = "call_" + Guid.NewGuid().ToString("N"),
                                    type = "function",
                                    function = new { name = call.Name, arguments = call.Arguments }
                                })
                                .ToArray()
                        }
                    }
                },
                usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 }
            });

    private static string Text(string content)
        =>
        JsonSerializer.Serialize(
            new
            {
                id = "chatcmpl-2",
                @object = "chat.completion",
                created = 1,
                model = "gpt-test",
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content } } },
                usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 }
            });

    private sealed class FlowContext
    {
        internal FlowContext(params string[] modelResponses)
            : this(new InMemoryAgentEntityStore(), modelResponses)
        {
        }

        // A context with the entity store of another one is the bot after a restart: the memory is empty, the storage is not
        internal FlowContext(InMemoryAgentEntityStore entityStore, params string[] modelResponses)
            : this(entityStore, null, modelResponses)
        {
        }

        internal FlowContext(
            InMemoryAgentEntityStore entityStore, InMemoryAgentScheduledRequestStore? scheduledRequests, params string[] modelResponses)
        {
            EntityStore = entityStore;
            var responses = new Queue<string>(modelResponses);
            Model = new(_ => FakeHttpMessageHandler.Json(responses.Dequeue()));

            Api = new(
                request => request.RequestUri!.AbsolutePath.EndsWith("swagger.json", StringComparison.Ordinal)
                    ? FakeHttpMessageHandler.Json(Specification)
                    : request.RequestUri.AbsolutePath.EndsWith("searchProjects", StringComparison.Ordinal)
                        ? FakeHttpMessageHandler.Json(SearchProjectsJson)
                        : request.RequestUri.AbsolutePath.EndsWith("getProjects", StringComparison.Ordinal) && UserProjectsStatusCode is not System.Net.HttpStatusCode.OK
                        ? FakeHttpMessageHandler.Json("""{"title":"about:blank","status":500}""", UserProjectsStatusCode)
                        : request.RequestUri.AbsolutePath.EndsWith("getProjects", StringComparison.Ordinal) && UserProjectsJson is not null
                        ? FakeHttpMessageHandler.Json(UserProjectsJson)
                        : request.RequestUri.AbsolutePath.EndsWith("getTimesheets", StringComparison.Ordinal)
                        ? FakeHttpMessageHandler.Json(TimesheetsJson)
                        : FakeHttpMessageHandler.Json(
                            ApiFailureBody is not null && ApiStatusCode is not System.Net.HttpStatusCode.OK ? ApiFailureBody : """{"isSuccess":true}""",
                            FailingBodyText is not null && request.Content!.ReadAsStringAsync().Result.Contains(FailingBodyText, StringComparison.Ordinal)
                                ? System.Net.HttpStatusCode.InternalServerError
                                : ApiStatusCode));

            var tool = new AgentToolOption("Timesheet", AgentToolType.OpenApi, new("https://apim.example/swagger/timesheet/swagger.json"))
            {
                BaseAddress = new("https://apim.example/timesheet/"),
                Audience = "api://timesheet",
                NoConfirmationOperations = ["search-projects", "update-profile", "get-timesheets", "get-projects"]
            };

            Service = new(
                new OpenAiKernelFactory(Model),
                new AgentToolLoader([tool], Api, new FakeAgentUserTokenProvider("user-token"), NullLoggerFactory.Instance),
                History,
                Actions,
                new AgentEntityCache(EntityStore),
                new("system prompt\n[[Schedule:start]]\n## Запросы по расписанию\n[[Schedule:end]]\n", TimeZoneInfo.Utc, Time),
                new(
                    new(TimeZoneInfo.Utc, MaxTextLength: 2000, MaxHistoryMessageCount: 20),
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Timesheet.search-projects", "Timesheet.update-profile", "Timesheet.get-timesheets", "Timesheet.get-projects" },
                    TimeSpan.FromMinutes(10))
                {
                    UserSettingsFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Timesheet.update-profile" }
                },
                Time,
                NullLogger.Instance,
                Rules,
                scheduledRequests);
        }

        internal InMemoryAgentUserRuleStore Rules { get; } = new();

        internal InMemoryAgentEntityStore EntityStore { get; }

        internal FakeHttpMessageHandler Model { get; }

        internal FakeHttpMessageHandler Api { get; }

        internal string SearchProjectsJson { get; set; } =
            $$"""{"isSuccess":true,"projects":[{"id":"{{ProjectId}}","name":"E2E Role test","type":"Project"}]}""";

        // The projects of the user; the common success body is returned if they are not set
        internal string? UserProjectsJson { get; set; }

        internal System.Net.HttpStatusCode UserProjectsStatusCode { get; set; } = System.Net.HttpStatusCode.OK;

        internal System.Net.HttpStatusCode ApiStatusCode { get; set; } = System.Net.HttpStatusCode.OK;

        // The body of a failed response; the success body is used if it is not set
        internal string? ApiFailureBody { get; set; }

        // A request whose body contains this text fails, the other requests succeed
        internal string? FailingBodyText { get; set; }

        internal InMemoryAgentActionStore Actions { get; } = new();

        internal RecordingHistoryStore History { get; } = new();

        internal MutableTime Time { get; } = new();

        internal AgentChatService Service { get; }

        internal string[] ApiPaths
            =>
            [.. Api.Requests.Select(static request => request.Uri.AbsolutePath).Where(static path => path.EndsWith("swagger.json", StringComparison.Ordinal) is false)];
    }

    private sealed class MutableTime : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
            =>
            Now;
    }

    private sealed class OpenAiKernelFactory(HttpMessageHandler handler) : IAgentKernelFactory
    {
        public Kernel Create()
        {
            var builder = Kernel.CreateBuilder();
            _ = builder.AddOpenAIChatCompletion("gpt-test", "test-key", httpClient: new HttpClient(handler, disposeHandler: false));

            return builder.Build();
        }
    }

    private sealed class RecordingHistoryStore : IAgentHistoryStore
    {
        internal List<(string UserText, string AssistantText)> Turns { get; } = [];

        public ValueTask<IReadOnlyList<AgentHistoryMessage>> GetAsync(
            AgentUserContext user, int maxCount, CancellationToken cancellationToken)
            =>
            new(
                Turns.SelectMany<(string UserText, string AssistantText), AgentHistoryMessage>(
                    static turn => [new(true, turn.UserText), new(false, turn.AssistantText)]).ToArray());

        public ValueTask AppendAsync(
            AgentUserContext user, string userText, string assistantText, int keepCount, CancellationToken cancellationToken)
        {
            Turns.Add((userText, assistantText));
            return default;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Localization;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentToolActionPreviewTest
{
    private static readonly DictionaryLocalizer Localizer = new(
        new()
        {
            ["DefaultTitle"] = "Подготовлено действие: {0}",
            ["PreviewHint"] = "Проверьте параметры.",
            ["PreviewHintMany"] = "Проверьте действия и подтвердите их все.",
            ["PreviewTitleMany"] = "Подготовлено действий: {0}",
            ["Title_create-timesheet"] = "Создать списание",
            ["Arg_date"] = "Дата",
            ["Arg_id"] = "Проект",
            ["Arg_finProject"] = "Проект (FIN)",
            ["Arg_duration"] = "Длительность",
            ["Arg_description"] = "Комментарий",
            ["HoursUnit"] = "ч",
            ["Value_Opportunity"] = "Сделка",
            ["Arg_delete-timesheet_id"] = "Списание",
            ["Value_Project"] = "Проект",
            ["Value_Lead"] = "Лид",
            ["LabelFrom_create-timesheet_id"] = "type",
            ["LabelFrom_id"] = "type"
        });

    [Fact]
    public static void Build_ScheduledRequestUpdate_ExpectChangedAndRemovedValuesStruckOut()
    {
        var localizer = new DictionaryLocalizer(new()
        {
            ["PreviewHint"] = "Проверьте параметры.",
            ["Title_update-scheduled-request"] = "Изменить запрос по расписанию",
            ["Arg_requestText"] = "Запрос",
            ["Arg_scheduleKind"] = "Периодичность",
            ["Arg_scheduleDays"] = "Дни недели",
            ["Arg_scheduleTime"] = "Время",
            ["Arg_scheduleZone"] = "Часовой пояс",
            ["Arg_scheduleDate"] = "Дата",
            ["Value_once"] = "Однократно",
            ["Value_weekly"] = "Каждую неделю",
            ["Value_friday"] = "пятница",
            ["TimeZone_Asia/Jerusalem"] = "Израиль"
        });
        var action = CreateAction(
            "update-scheduled-request",
            new("requestId", "request1")
            {
                Details =
                [
                    new("requestText", "Send my agenda"), new("scheduleKind", "once"), new("scheduleTime", "18:00"),
                    new("scheduleZone", "Asia/Jerusalem"), new("scheduleDate", "2026-12-10")
                ]
            },
            new("requestText", "Send my agenda"),
            new("scheduleKind", "weekly"),
            new("scheduleTime", "18:30"),
            new("scheduleZone", "Asia/Jerusalem"),
            new("scheduleDays", "friday"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, localizer, "ru");

        Assert.Equal(
            "<p><b>Изменить запрос по расписанию</b></p><table compact>" +
            "<tr><th align=\"left\">Запрос</th><td>Send my agenda</td></tr>" +
            "<tr><th align=\"left\">Периодичность</th><td><s>Однократно</s><br>Каждую неделю</td></tr>" +
            "<tr><th align=\"left\">Время</th><td><s>18:00</s><br>18:30</td></tr>" +
            "<tr><th align=\"left\">Часовой пояс</th><td>Израиль</td></tr>" +
            "<tr><th align=\"left\">Дата</th><td><s>10 декабря 2026, четверг</s></td></tr>" +
            "<tr><th align=\"left\">Дни недели</th><td>пятница</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
        Assert.Contains("<b>Время:</b> <s>18:00</s> → 18:30", fallback);
        Assert.Contains("<b>Дата:</b> <s>10 декабря 2026, четверг</s>\n", fallback);
        Assert.DoesNotContain("request1", rich);
    }

    [Theory]
    [InlineData("create-scheduled-request", "Создать запрос по расписанию")]
    [InlineData("delete-scheduled-request", "Удалить запрос по расписанию")]
    [InlineData("resume-scheduled-request", "Возобновить запрос по расписанию")]
    public static void Build_ScheduledRequestAction_ExpectLocalizedScheduleAndExactRequestText(string function, string title)
    {
        var localizer = new DictionaryLocalizer(new()
        {
            ["Title_" + function] = title,
            ["Arg_requestText"] = "Запрос",
            ["Arg_scheduleKind"] = "Периодичность",
            ["Arg_scheduleDays"] = "Дни недели",
            ["Arg_scheduleTime"] = "Время",
            ["Arg_scheduleZone"] = "Часовой пояс",
            ["Arg_scheduleEnd"] = "Последняя дата запуска",
            ["Value_weekly"] = "Каждую неделю",
            ["Value_monday"] = "понедельник",
            ["TimeZone_Europe/Moscow"] = "Москва"
        });
        var action = CreateAction(
            function,
            new("requestText", "Send <agenda> for 2026-12-07"),
            new("scheduleKind", "weekly"),
            new("scheduleDays", "monday"),
            new("scheduleTime", "16:30"),
            new("scheduleZone", "Europe/Moscow"),
            new("scheduleEnd", "2026-12-31"));

        var (rich, _) = AgentToolActionPreview.Build(action, localizer, "ru");

        Assert.Contains(title, rich);
        Assert.Contains("Send &lt;agenda&gt; for 2026-12-07", rich);
        Assert.Contains("Каждую неделю", rich);
        Assert.Contains("понедельник", rich);
        Assert.Contains("16:30", rich);
        Assert.Contains("Москва", rich);
        Assert.Contains("Последняя дата запуска", rich);
    }

    [Fact]
    public static void Build_KnownOperation_ExpectLocalizedLabelsResolvedNamesAndEncodedValues()
    {
        var action = CreateAction(
            "create-timesheet",
            new("date", "2026-11-27"),
            new("id", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "R&D <test>"),
            new("type", "Project"),
            new("duration", "2"),
            new("description", "<b>#Test</b>"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Equal(
            "<p><b>Создать списание</b></p><table compact>" +
            "<tr><th align=\"left\">Дата</th><td>27 ноября 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">&#128193; Проект</th><td>R&amp;D &lt;test&gt;</td></tr>" +
            "<tr><th align=\"left\">Длительность</th><td>2&#160;ч</td></tr>" +
            "<tr><th align=\"left\">Комментарий</th><td>&lt;b&gt;#Test&lt;/b&gt;</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);

        Assert.Equal(
            "<b>Создать списание</b>\n\n<b>Дата:</b> 27 ноября 2026, пятница\n<b>&#128193; Проект:</b> R&amp;D &lt;test&gt;\n" +
            "<b>Длительность:</b> 2&#160;ч\n<b>Комментарий:</b> &lt;b&gt;#Test&lt;/b&gt;\n\nПроверьте параметры.",
            fallback);
    }

    [Fact]
    public static void Build_UnknownOperationAndUnresolvedIdentifier_ExpectDefaultTitleAndRawValue()
    {
        var action = CreateAction("archive-<project>", new AgentActionArgument("id", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<b>Подготовлено действие: archive-&lt;project&gt;</b>", rich);
        Assert.Contains("<td>839bb7ea-6e1f-4ba0-a5fb-a63769a20e65</td>", rich);
    }

    [Fact]
    public static void Build_ArgumentLabelIsDefinedForOperation_ExpectOperationLabelWins()
    {
        var (rich, _) = AgentToolActionPreview.Build(CreateAction("delete-timesheet", new AgentActionArgument("id", "x", "2026-11-24 E2E 2")), Localizer, "en");

        Assert.Contains("<th align=\"left\">Списание</th><td>24 November 2026, Tuesday E2E 2</td>", rich);
    }

    [Fact]
    public static void Build_ProjectOfAnotherType_ExpectOneRowWithTypeAsLabelAndNameAsValue()
    {
        var action = CreateAction(
            "create-timesheet",
            new AgentActionArgument("id", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Test"),
            new AgentActionArgument("type", "Lead"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<table compact><tr><th align=\"left\">&#127919; Лид</th><td>Test</td></tr></table>", rich);
        Assert.Contains("\n<b>&#127919; Лид:</b> Test\n", fallback);
    }

    [Fact]
    public static void Build_TypeArgumentWithoutProject_ExpectTypeIsShownAsOwnRow()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("update-timesheet", new AgentActionArgument("type", "Lead")), Localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">type</th><td>&#127919; Лид</td></tr>", rich);
    }

    [Fact]
    public static void Build_TimeEntrySummary_ExpectLocalizedProjectTypeBeforeProjectName()
    {
        var cache = new AgentEntityCache();
        cache.Remember(
            15,
            """{"timesheets":[{"id":"27a82cb6-ee49-45a1-a623-75f9304ed000","projectType":"Lead","projectName":"Test","duration":2,"date":"2026-11-27"}]}""");

        var display = cache.FindDisplay(15, "27a82cb6-ee49-45a1-a623-75f9304ed000");
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("delete-timesheet", new AgentActionArgument("id", "27a82cb6-ee49-45a1-a623-75f9304ed000", display)), Localizer, "ru");

        Assert.Contains("<td>27 ноября 2026, пятница · &#127919; Test · 2</td>".Replace("·", "&#183;"), rich);
    }

    [Fact]
    public static void Build_DeleteTimeEntry_ExpectFieldsOfTheEntryAsRowsLikeOnCreation()
    {
        var cache = new AgentEntityCache();
        cache.Remember(
            15,
            """
            {"timesheets":[{"id":"27a82cb6-ee49-45a1-a623-75f9304ed000","projectId":"839bb7ea-6e1f-4ba0-a5fb-a63769a20e65",
              "projectType":"Lead","projectName":"Test","duration":1.5,"description":"Созвон","date":"2026-11-27","isActive":true}]}
            """);

        var entity = cache.Find(15, "27a82cb6-ee49-45a1-a623-75f9304ed000");
        var action = CreateAction(
            "delete-timesheet",
            new AgentActionArgument("timesheetId", "27a82cb6-ee49-45a1-a623-75f9304ed000", entity?.Display) { Details = entity?.Details });

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<table compact>" +
            "<tr><th align=\"left\">Дата</th><td>27 ноября 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">&#127919; Лид</th><td>Test</td></tr>" +
            "<tr><th align=\"left\">Длительность</th><td>1.5&#160;ч</td></tr>" +
            "<tr><th align=\"left\">Комментарий</th><td>Созвон</td></tr>" +
            "</table>",
            rich);

        Assert.Contains("\n<b>Дата:</b> 27 ноября 2026, пятница\n<b>&#127919; Лид:</b> Test\n", fallback);
        Assert.DoesNotContain("timesheetId", rich);
    }

    private static readonly AgentActionArgument[] EntryDetails =
    [
        new("date", "2026-11-27"),
        new("id", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Test"),
        new("type", "Lead"),
        new("duration", "1.5"),
        new("description", "Созвон")
    ];

    private static AgentPendingAction CreateUpdateAction(params AgentActionArgument[] newValues)
        =>
        CreateAction(
            "update-timesheet",
            [new("timesheetId", "27a82cb6-ee49-45a1-a623-75f9304ed000", "2026-11-27 Test 1.5") { Details = EntryDetails }, .. newValues]);

    [Fact]
    public static void Build_UpdateTimeEntry_ExpectFieldsOfTheEntryAndOnlyChangedValuesAreStruckOutAboveNewOnes()
    {
        var action = CreateUpdateAction(
            new("date", "2026-11-27"),
            new("id", "839BB7EA-6E1F-4BA0-A5FB-A63769A20E65", "Test"),
            new("type", "Lead"),
            new("duration", "2"),
            new("description", "Созвон с клиентом"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<table compact>" +
            "<tr><th align=\"left\">Дата</th><td>27 ноября 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">&#127919; Лид</th><td>Test</td></tr>" +
            "<tr><th align=\"left\">Длительность</th><td><s>1.5&#160;ч</s><br>2&#160;ч</td></tr>" +
            "<tr><th align=\"left\">Комментарий</th><td><s>Созвон</s><br>Созвон с клиентом</td></tr>" +
            "</table>",
            rich);

        Assert.Contains(
            "\n<b>Дата:</b> 27 ноября 2026, пятница\n<b>&#127919; Лид:</b> Test\n" +
            "<b>Длительность:</b> <s>1.5&#160;ч</s> → 2&#160;ч\n<b>Комментарий:</b> <s>Созвон</s> → Созвон с клиентом",
            fallback);

        Assert.DoesNotContain("timesheetId", rich);
        // The message sanitizer keeps the struck out values; it only writes the non-breaking space as a character
        Assert.Equal(rich.Replace("&#160;", "\u00A0"), AgentRichHtml.Prepare(rich).Html);
    }

    [Fact]
    public static void Build_UpdateTimeEntryWithProjectOfAnotherType_ExpectOldTypeAndOldNameAreStruckOut()
    {
        var action = CreateUpdateAction(
            new("id", "11111111-6e1f-4ba0-a5fb-a63769a20e65", "X5 <new>"), new("type", "Project"), new("date", "2026-11-26"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">Дата</th><td><s>27 ноября 2026, пятница</s><br>26 ноября 2026, четверг</td></tr>", rich);

        Assert.Contains(
            "<tr><th align=\"left\"><s>&#127919; Лид</s><br>&#128193; Проект</th><td><s>Test</s><br>X5 &lt;new&gt;</td></tr>", rich);

        Assert.Contains("\n<b><s>&#127919; Лид</s> &#128193; Проект:</b> <s>Test</s> → X5 &lt;new&gt;", fallback);

        // The fields that the update does not mention are shown as they are
        Assert.Contains("<tr><th align=\"left\">Длительность</th><td>1.5&#160;ч</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Комментарий</th><td>Созвон</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryWithAnotherProjectOfTheSameType_ExpectOnlyNameIsStruckOut()
    {
        var action = CreateUpdateAction(new("id", "11111111-6e1f-4ba0-a5fb-a63769a20e65", "Another"), new("type", "Lead"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">&#127919; Лид</th><td><s>Test</s><br>Another</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryWithFieldTheEntryDoesNotHave_ExpectNewRowWithoutOldValue()
    {
        var details = new AgentActionArgument[] { new("date", "2026-11-27"), new("duration", "1.5") };
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", "27a82cb6-ee49-45a1-a623-75f9304ed000", "2026-11-27 Test 1.5") { Details = details },
            new AgentActionArgument("duration", "1.50"),
            new AgentActionArgument("description", "#Test"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<table compact>" +
            "<tr><th align=\"left\">Дата</th><td>27 ноября 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">Длительность</th><td>1.5&#160;ч</td></tr>" +
            "<tr><th align=\"left\">Комментарий</th><td>#Test</td></tr>" +
            "</table>",
            rich);
    }

    [Fact]
    public static void Build_UpdateWithUnknownEntry_ExpectIdentifierRowAndNewValues()
    {
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", "27a82cb6-ee49-45a1-a623-75f9304ed000"),
            new AgentActionArgument("duration", "2"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<th align=\"left\">timesheetId</th><td>27a82cb6-ee49-45a1-a623-75f9304ed000</td>", rich);
        Assert.Contains("<th align=\"left\">Длительность</th><td>2&#160;ч</td>", rich);
    }

    [Theory]
    [InlineData("2", "2&#160;ч")]
    [InlineData("0.50", "0.5&#160;ч")]
    [InlineData("полчаса", "полчаса")]
    public static void Build_Duration_ExpectHoursUnitInTheValue(string duration, string expected)
    {
        var (rich, fallback) = AgentToolActionPreview.Build(
            CreateAction("create-timesheet", new AgentActionArgument("duration", duration)), Localizer, "ru");

        Assert.Contains($"<tr><th align=\"left\">Длительность</th><td>{expected}</td></tr>", rich);
        Assert.Contains($"\n<b>Длительность:</b> {expected}\n", fallback);
    }

    private const string FinEntryId = "27a82cb6-ee49-45a1-a623-75f9304ed0f1";

    private static AgentEntity? RememberEntryWithFinProject(string projectType, string? finProjectName)
    {
        var cache = new AgentEntityCache();
        var finProject = finProjectName is null ? string.Empty : $""","finProjectId":"7c0e9c0a-6f5b-4f6e-9a57-0d8c2d1b9f11","finProjectName":"{finProjectName}" """;

        cache.Remember(
            15,
            $$"""
            {"timesheets":[{"id":"{{FinEntryId}}","projectId":"839bb7ea-6e1f-4ba0-a5fb-a63769a20e65","projectType":"{{projectType}}",
              "projectName":"Test","duration":1.5,"description":"Созвон","date":"2026-11-27"{{finProject}}}]}
            """);

        return cache.Find(15, FinEntryId);
    }

    [Theory]
    [InlineData("Lead", "&#127919; Лид")]
    [InlineData("Opportunity", "&#129309; Сделка")]
    [InlineData("Incident", "&#128736;\uFE0F Incident")]
    public static void Build_DeleteTimeEntryOfLeadOpportunityOrIncident_ExpectFinProjectRowRightAfterTheProjectRow(
        string projectType, string expectedLabel)
    {
        var entity = RememberEntryWithFinProject(projectType, "Presales (MS)");
        var action = CreateAction(
            "delete-timesheet", new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details });

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            $"<tr><th align=\"left\">{expectedLabel}</th><td>Test</td></tr>" +
            "<tr><th align=\"left\">Проект (FIN)</th><td>Presales (MS)</td></tr>" +
            "<tr><th align=\"left\">Длительность</th>",
            rich);

        Assert.Contains("\n<b>Проект (FIN):</b> Presales (MS)\n", fallback);
    }

    [Fact]
    public static void Build_DeleteTimeEntryOfProject_ExpectNoFinProjectRow()
    {
        var entity = RememberEntryWithFinProject("Project", "Test");
        var action = CreateAction(
            "delete-timesheet", new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details });

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">&#128193; Проект</th><td>Test</td></tr><tr><th align=\"left\">Длительность</th>", rich);
        Assert.DoesNotContain("FIN", rich);
    }

    [Fact]
    public static void Build_DeleteTimeEntryWithoutFinProject_ExpectNoFinProjectRow()
    {
        var entity = RememberEntryWithFinProject("Lead", null);
        var action = CreateAction(
            "delete-timesheet", new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details });

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.DoesNotContain("FIN", rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryOfLeadWithoutProjectChange_ExpectFinProjectOfTheEntry()
    {
        var entity = RememberEntryWithFinProject("Lead", "Presales (MS)");
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details },
            new AgentActionArgument("id", "839BB7EA-6E1F-4BA0-A5FB-A63769A20E65", "Test"),
            new AgentActionArgument("type", "Lead"),
            new AgentActionArgument("duration", "2"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<tr><th align=\"left\">&#127919; Лид</th><td>Test</td></tr><tr><th align=\"left\">Проект (FIN)</th><td>Presales (MS)</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryWithAnotherProject_ExpectFinProjectOfTheOldProjectIsNotShown()
    {
        var entity = RememberEntryWithFinProject("Lead", "Presales (MS)");
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details },
            new AgentActionArgument("id", "11111111-6e1f-4ba0-a5fb-a63769a20e65", "Another"),
            new AgentActionArgument("type", "Lead"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">&#127919; Лид</th><td><s>Test</s><br>Another</td></tr>", rich);
        Assert.DoesNotContain("FIN", rich);
    }

    private const string LeadId = "0c3b8a52-1f0e-4a5b-9d1c-8a7e4f2b6c10";

    // The argument of a project as the bot captures it: the name and the project the time is accounted for
    // come from the project list or the search result of the service
    private static AgentActionArgument RememberProjectArgument(string type, string? finProjectName)
    {
        var cache = new AgentEntityCache();
        var finProject = finProjectName is null ? string.Empty : $""","finProjectName":"{finProjectName}" """;

        cache.Remember(15, $$"""{"projects":[{"id":"{{LeadId}}","name":"Some lead","type":"{{type}}"{{finProject}}}]}""");

        var entity = cache.Find(15, LeadId);
        return new("id", LeadId, entity?.Display) { FinProject = entity?.FinProject };
    }

    [Theory]
    [InlineData("Lead", "&#127919; Лид")]
    [InlineData("Opportunity", "&#129309; Сделка")]
    public static void Build_CreateTimeEntryOfLeadOrOpportunity_ExpectFinProjectRowRightAfterTheProjectRow(string type, string expectedLabel)
    {
        var action = CreateAction(
            "create-timesheet",
            new("date", "2026-11-27"),
            RememberProjectArgument(type, "Presales (MS)"),
            new("type", type),
            new("duration", "2"),
            new("description", "#Test"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<table compact>" +
            "<tr><th align=\"left\">Дата</th><td>27 ноября 2026, пятница</td></tr>" +
            $"<tr><th align=\"left\">{expectedLabel}</th><td>Some lead</td></tr>" +
            "<tr><th align=\"left\">Проект (FIN)</th><td>Presales (MS)</td></tr>" +
            "<tr><th align=\"left\">Длительность</th><td>2&#160;ч</td></tr>" +
            "<tr><th align=\"left\">Комментарий</th><td>#Test</td></tr>" +
            "</table>",
            rich);

        Assert.Contains("\n<b>Проект (FIN):</b> Presales (MS)\n", fallback);
    }

    [Theory]
    [InlineData("Project", "Some lead")]
    [InlineData("Lead", null)]
    public static void Build_CreateTimeEntryOfProjectOrWithoutKnownFinProject_ExpectNoFinProjectRow(string type, string? finProjectName)
    {
        var action = CreateAction(
            "create-timesheet", RememberProjectArgument(type, finProjectName), new AgentActionArgument("type", type), new AgentActionArgument("duration", "2"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.DoesNotContain("FIN", rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryWithAnotherLead_ExpectOldFinProjectStruckOutAboveTheNewOne()
    {
        var entity = RememberEntryWithFinProject("Lead", "Presales (MS)");
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details },
            RememberProjectArgument("Lead", "Presales (Yandex)"),
            new AgentActionArgument("type", "Lead"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<tr><th align=\"left\">&#127919; Лид</th><td><s>Test</s><br>Some lead</td></tr>" +
            "<tr><th align=\"left\">Проект (FIN)</th><td><s>Presales (MS)</s><br>Presales (Yandex)</td></tr>",
            rich);
    }

    [Fact]
    public static void Build_UpdateTimeEntryOfProjectWithLead_ExpectFinProjectRowRightAfterTheProjectRow()
    {
        var entity = RememberEntryWithFinProject("Project", "Test");
        var action = CreateAction(
            "update-timesheet",
            new AgentActionArgument("timesheetId", FinEntryId, entity?.Display) { Details = entity?.Details },
            RememberProjectArgument("Lead", "Presales (Yandex)"),
            new AgentActionArgument("type", "Lead"));

        var (rich, _) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.Contains(
            "<tr><th align=\"left\"><s>&#128193; Проект</s><br>&#127919; Лид</th><td><s>Test</s><br>Some lead</td></tr>" +
            "<tr><th align=\"left\">Проект (FIN)</th><td>Presales (Yandex)</td></tr>" +
            "<tr><th align=\"left\">Длительность</th>",
            rich);
    }

    [Fact]
    public static void Build_DeleteWithUnknownEntry_ExpectIdentifierRow()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("delete-timesheet", new AgentActionArgument("timesheetId", "27a82cb6-ee49-45a1-a623-75f9304ed000")), Localizer, "ru");

        Assert.Contains("<th align=\"left\">timesheetId</th><td>27a82cb6-ee49-45a1-a623-75f9304ed000</td>", rich);
    }

    [Fact]
    public static void BuildCallbackData_GuidActionId_ExpectDataFitsTelegramLimit()
    {
        var data = AgentChatReplySender.BuildCallbackData(Guid.NewGuid().ToString("N"), isConfirmed: true);

        Assert.StartsWith("agent-tool:c:", data);
        Assert.True(Encoding.UTF8.GetByteCount(data) <= 64);
    }

    [Fact]
    public static void EntityCache_ToolResults_ExpectNamesAndSummariesByIdentifier()
    {
        var cache = new AgentEntityCache();

        cache.Remember(
            15,
            """
            {"isSuccess":true,
             "projects":[{"id":"839BB7EA-6E1F-4BA0-A5FB-A63769A20E65","name":"E2E Role test","type":"Project"}],
             "timesheets":[{"id":"27a82cb6-ee49-45a1-a623-75f9304ed000","projectName":"X5","duration":7.5,"description":"#Work","date":"2026-11-24"}]}
            """);
        cache.Remember(15, "not json");

        Assert.Equal("E2E Role test", cache.FindDisplay(15, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"));
        Assert.Equal("2026-11-24 · X5 · 7.5 · #Work", cache.FindDisplay(15, "27A82CB6-EE49-45A1-A623-75F9304ED000"));
        Assert.Null(cache.FindDisplay(15, "00000000-0000-0000-0000-000000000001"));
        Assert.Null(cache.FindDisplay(15, "#Test"));

        // Names are kept per user
        Assert.Null(cache.FindDisplay(16, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"));
    }

    [Fact]
    public static void Build_SeveralCalls_ExpectCommonHeadingAndNumberedActions()
    {
        var action = new AgentPendingAction(
            "id",
            new(15, 27),
            [
                new("Timesheet", "create-timesheet", "{}", [new("date", "2026-11-23"), new("duration", "2")]),
                new("Timesheet", "create-timesheet", "{}", [new("date", "2026-11-24"), new("duration", "3")])
            ],
            DateTimeOffset.MaxValue);

        var (rich, fallback) = AgentToolActionPreview.Build(action, Localizer, "ru");

        Assert.StartsWith("<h3>Подготовлено действий: 2</h3><p><b>1. Создать списание</b></p><table compact>", rich);
        Assert.Contains("</table><p><b>2. Создать списание</b></p><table compact>", rich);
        Assert.EndsWith("<p>Проверьте действия и подтвердите их все.</p>", rich);

        Assert.StartsWith("<b>Подготовлено действий: 2</b>\n\n<b>1. Создать списание</b>\n", fallback);
        Assert.Contains("\n\n<b>2. Создать списание</b>\n", fallback);
    }

    [Theory]
    [InlineData("2026-12-01T10:00:00+03:00", "1 декабря 2026, вторник 10:00")]
    [InlineData("2026-12-01T10:30", "1 декабря 2026, вторник 10:30")]
    [InlineData("2026-12-01T07:00:00.000Z", "1 декабря 2026, вторник 07:00")]
    public static void Build_DateTimeArgument_ExpectDateWithDayOfWeekAndTime(string value, string expected)
    {
        var (rich, _) = AgentToolActionPreview.Build(CreateAction("create_meeting", new AgentActionArgument("start", value)), Localizer, "ru");

        Assert.Contains($"<td>{expected}</td>", rich);
    }

    [Theory]
    [InlineData("\"text\"", "text")]
    [InlineData("2.50", "2.5")]
    [InlineData("true", "true")]
    [InlineData("[\"anna@example.com\",\"petr@example.com\"]", "anna@example.com, petr@example.com")]
    [InlineData("[]", "")]
    [InlineData("[1,2]", "[1,2]")]
    [InlineData("{\"id\":1}", "{\"id\":1}")]
    public static void FormatArgumentValue_ExpectTextForUser(string json, string expected)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(expected, AgentToolInvocationFilter.FormatArgumentValue(document.RootElement));
    }

    [Fact]
    public static void NormalizeArguments_TextValuesOfTypedParameters_ExpectJsonOfDeclaredTypes()
    {
        var parameters = new[]
        {
            Parameter("subject", """{"type":"string"}"""),
            Parameter("attendees", """{"type":["array","null"],"items":{"type":"string"}}"""),
            Parameter("isOnlineMeeting", """{"type":"boolean"}"""),
            Parameter("top", """{"type":"integer"}"""),
            Parameter("broken", """{"type":"array"}"""),
            new Microsoft.SemanticKernel.KernelParameterMetadata("noSchema")
        };

        var arguments = new Microsoft.SemanticKernel.KernelArguments
        {
            ["subject"] = "[not a list]",
            ["attendees"] = """["anna@example.com"]""",
            ["isOnlineMeeting"] = "True",
            ["top"] = "5",
            ["broken"] = "not json",
            ["noSchema"] = "[]"
        };

        AgentToolInvocationFilter.NormalizeArguments(parameters, arguments);

        Assert.Equal("[not a list]", arguments["subject"]);
        Assert.Equal("anna@example.com", Assert.IsType<System.Text.Json.JsonElement>(arguments["attendees"])[0].GetString());
        Assert.True(Assert.IsType<System.Text.Json.JsonElement>(arguments["isOnlineMeeting"]).GetBoolean());
        Assert.Equal(5, Assert.IsType<System.Text.Json.JsonElement>(arguments["top"]).GetInt32());
        Assert.Equal("not json", arguments["broken"]);
        Assert.Equal("[]", arguments["noSchema"]);

        static Microsoft.SemanticKernel.KernelParameterMetadata Parameter(string name, string schema)
            =>
            new(name) { Schema = Microsoft.SemanticKernel.KernelJsonSchema.Parse(schema) };
    }

    [Fact]
    public static void EntityCache_MeetingWithOpaqueId_ExpectNameByIdButShortIdsIgnored()
    {
        var cache = new AgentEntityCache();
        var meetingId = "AAMkAGI2TG93AAA=" + new string('x', 120);

        cache.Remember(
            15,
            $$"""{"meetings":[{"id":"{{meetingId}}","name":"2026-12-01 16:00 Тест","subject":"Тест"},{"id":"short","name":"Code"}]}""");

        Assert.Equal("2026-12-01 16:00 Тест", cache.FindDisplay(15, meetingId));
        Assert.Null(cache.FindDisplay(15, "short"));
        Assert.Null(cache.FindDisplay(16, meetingId));
    }

    [Fact]
    public static void EntityCache_McpResultWithJsonInText_ExpectMeetingsAndPeopleRemembered()
    {
        var cache = new AgentEntityCache();
        var meetingId = "AAMkAGE4NDI2ZDJiLWMwYWUt" + new string('x', 120);

        // An MCP tool result: the JSON of the tool is the text of a content block
        var meetings = $$"""{"meetings":[{"id":"{{meetingId}}","name":"Test (2026-12-02 17:00)","subject":"Test"}]}""";
        var people = """[{"name":"Kristina Yakovleva","email":"kyakovleva@example.com"}]""";
        cache.Remember(15, System.Text.Json.JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = meetings } } }));
        cache.Remember(15, System.Text.Json.JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = people } } }));

        Assert.Equal("Test (2026-12-02 17:00)", cache.FindDisplay(15, meetingId));
        Assert.Equal("Kristina Yakovleva", cache.FindDisplay(15, "KYakovleva@example.com"));
    }

    [Fact]
    public static void Build_MeetingAttendeesWithNames_ExpectNamesAndMe()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["PreviewHint"] = "Проверьте параметры.",
                ["Arg_create_meeting_attendees"] = "Участники",
                ["Value_me"] = "Я"
            });

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("attendees", "me, kyakovleva@example.com", "me, Kristina Yakovleva")),
            localizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Участники</th><td>Я, Kristina Yakovleva</td></tr>", rich);
    }

    private static readonly DictionaryLocalizer MeetingChangeLocalizer = new(
        new()
        {
            ["PreviewHint"] = "Проверьте параметры.",
            ["Title_update_meeting"] = "Изменить встречу",
            ["Title_cancel_meeting"] = "Отменить встречу",
            ["Arg_meetingId"] = "Встреча",
            ["Arg_meetingStart"] = "Начало встречи",
            ["Arg_meetingSubject"] = "Тема встречи",
            ["Arg_scope"] = "Что меняем",
            ["Arg_date"] = "Дата",
            ["Arg_update_meeting_subject"] = "Тема",
            ["Arg_update_meeting_time"] = "Время",
            ["Arg_update_meeting_location"] = "Место",
            ["Arg_update_meeting_timesheetComment"] = "Комментарий для списания",
            ["Arg_update_meeting_addAttendees"] = "Пригласить",
            ["Arg_cancel_meeting_subject"] = "Тема",
            ["Arg_cancel_meeting_time"] = "Время",
            ["LabelFrom_update_meeting_projectId"] = "projectType",
            ["Value_Opportunity"] = "Сделка",
            ["Value_occurrence"] = "Только эта встреча",
            ["Value_series"] = "Вся серия",
            ["Value_me"] = "Я"
        });

    private static AgentActionArgument KnownMeeting()
        =>
        new("meetingId", "AAMk...", "X5 Meeting yf (2026-12-07 13:30)")
        {
            Details =
            [
                new("subject", "X5 Meeting yf"),
                new("start", "2026-12-07T13:30:00+03:00"),
                new("end", "2026-12-07T14:00:00+03:00"),
                new("location", "Teams"),
                new("projectId", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "AMBY. CRM"),
                new("projectType", "Opportunity"),
                new("timesheetComment", "#Sync")
            ]
        };

    [Fact]
    public static void Build_UpdateMeetingTitle_ExpectMeetingFieldsWithOldTitleStruckOutAndNoSearchKeys()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownMeeting(),
                new AgentActionArgument("meetingStart", "2026-12-07T13:30:00+03:00"),
                new AgentActionArgument("meetingSubject", "X5 Meeting yf"),
                new AgentActionArgument("scope", "occurrence"),
                new AgentActionArgument("subject", "X5 Meeting")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Изменить встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td><s>X5 Meeting yf</s><br>X5 Meeting</td></tr>" +
            "<tr><th align=\"left\">Дата</th><td>7 декабря 2026, понедельник</td></tr>" +
            "<tr><th align=\"left\">Время</th><td>13:30–14:00</td></tr>" +
            "<tr><th align=\"left\">Место</th><td>Teams</td></tr>" +
            "<tr><th align=\"left\">&#129309; Сделка</th><td>AMBY. CRM</td></tr>" +
            "<tr><th align=\"left\">Комментарий для списания</th><td>#Sync</td></tr>" +
            "<tr><th align=\"left\">Что меняем</th><td>Только эта встреча</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_UpdateMeetingStartWithoutEnd_ExpectOldTimeStruckOutAndSameDuration()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", KnownMeeting(), new AgentActionArgument("start", "2026-12-08T15:00:00")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Дата</th><td><s>7 декабря 2026, понедельник</s><br>8 декабря 2026, вторник</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Время</th><td><s>13:30–14:00</s><br>15:00–15:30</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Тема</th><td>X5 Meeting yf</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateSeriesStartTime_ExpectOnlyTimeChanged()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownMeeting(),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("startTime", "15:00"),
                new AgentActionArgument("addAttendees", "me, anna@example.com")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Дата</th><td>7 декабря 2026, понедельник</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Время</th><td><s>13:30–14:00</s><br>15:00–15:30</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Что меняем</th><td>Вся серия</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Пригласить</th><td>Я, anna@example.com</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateUnknownMeetingWithName_ExpectMeetingNameAndNewTimeWithoutSearchKeys()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                new AgentActionArgument("meetingId", "AAMk...", "Тест создания (2026-12-01 16:00)"),
                new AgentActionArgument("meetingStart", "2026-12-01T16:00:00+03:00"),
                new AgentActionArgument("meetingSubject", "Тест создания"),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("startTime", "15:00")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Изменить встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Встреча</th><td>Тест создания (1 декабря 2026, вторник 16:00)</td></tr>" +
            "<tr><th align=\"left\">Что меняем</th><td>Вся серия</td></tr>" +
            "<tr><th align=\"left\">Время</th><td>15:00</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_UpdateMeetingNotSeenByBot_ExpectOldValuesFromSearchKeysStruckOutAndNoId()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                new AgentActionArgument("meetingId", "AAMkAGE4NDI2ZDJiLWMwYWUt"),
                new AgentActionArgument("meetingStart", "2026-12-04T11:00:00+03:00"),
                new AgentActionArgument("meetingSubject", "X5 Daily"),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("subject", "X5. Daily"),
                new AgentActionArgument("startTime", "12:00")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Изменить встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td><s>X5 Daily</s><br>X5. Daily</td></tr>" +
            "<tr><th align=\"left\">Дата</th><td>4 декабря 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">Время</th><td><s>11:00</s><br>12:00</td></tr>" +
            "<tr><th align=\"left\">Что меняем</th><td>Вся серия</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_CancelMeeting_ExpectTitleDateAndTimeOnly()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "cancel_meeting",
                KnownMeeting(),
                new AgentActionArgument("meetingStart", "2026-12-07T13:30:00+03:00"),
                new AgentActionArgument("meetingSubject", "X5 Meeting yf")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Отменить встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td>X5 Meeting yf</td></tr>" +
            "<tr><th align=\"left\">Дата</th><td>7 декабря 2026, понедельник</td></tr>" +
            "<tr><th align=\"left\">Время</th><td>13:30–14:00</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_MeetingWithProject_ExpectProjectRowWithIconAndHiddenNameAndEmptyAttendees()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["PreviewHint"] = "Проверьте параметры.",
                ["Title_create_meeting"] = "Создать встречу",
                ["Arg_create_meeting_subject"] = "Тема",
                ["Arg_create_meeting_attendees"] = "Участники",
                ["LabelFrom_create_meeting_projectId"] = "projectType",
                ["Hidden_create_meeting_projectName"] = "true",
                ["Value_Opportunity"] = "Сделка"
            });

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Планирование"),
                new AgentActionArgument("attendees", string.Empty),
                new AgentActionArgument("projectId", "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "AMBY. CRM"),
                new AgentActionArgument("projectType", "Opportunity"),
                new AgentActionArgument("projectName", "AMBY. CRM")),
            localizer,
            "ru");

        Assert.Equal(
            "<p><b>Создать встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td>Планирование</td></tr>" +
            "<tr><th align=\"left\">&#129309; Сделка</th><td>AMBY. CRM</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    private static readonly DictionaryLocalizer MeetingLocalizer = new(
        new()
        {
            ["PreviewHint"] = "Проверьте параметры.",
            ["Title_create_meeting"] = "Создать встречу",
            ["Arg_create_meeting_subject"] = "Тема",
            ["Arg_create_meeting_date"] = "Дата",
            ["Arg_create_meeting_seriesStart"] = "Начало серии",
            ["Arg_create_meeting_time"] = "Время",
            ["Arg_create_meeting_repeat"] = "Повторение",
            ["Arg_create_meeting_myTime"] = "У меня",
            ["Arg_create_meeting_repeatUntil"] = "Конец серии",
            ["Arg_create_meeting_repeatCount"] = "Количество встреч",
            ["Arg_create_meeting_isOnlineMeeting"] = "Ссылка Teams",
            ["Value_weekly"] = "Каждую неделю",
            ["Value_weekdays"] = "По будням",
            ["RepeatEvery_weekly"] = "Раз в {0} нед.",
            ["Value_monday"] = "понедельник",
            ["Value_wednesday"] = "среда",
            ["Value_friday"] = "пятница",
            ["Value_true"] = "Да"
        });

    [Fact]
    public static void Build_MeetingSeries_ExpectSeriesStartTimeRepeatWithDaysAndEnd()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Синк"),
                new AgentActionArgument("start", "2026-11-30T12:00:00"),
                new AgentActionArgument("end", "2026-11-30T12:30:00"),
                new AgentActionArgument("isOnlineMeeting", "true"),
                new AgentActionArgument("repeat", "weekly"),
                new AgentActionArgument("repeatDays", "monday, wednesday, friday"),
                new AgentActionArgument("repeatUntil", "2026-12-31")),
            MeetingLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Создать встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td>Синк</td></tr>" +
            "<tr><th align=\"left\">Начало серии</th><td>30 ноября 2026, понедельник</td></tr>" +
            "<tr><th align=\"left\">Время</th><td>12:00–12:30</td></tr>" +
            "<tr><th align=\"left\">Повторение</th><td>Каждую неделю: понедельник, среда, пятница</td></tr>" +
            "<tr><th align=\"left\">Конец серии</th><td>31 декабря 2026, четверг</td></tr>" +
            "<tr><th align=\"left\">Ссылка Teams</th><td>Да</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_MeetingSeriesEveryTwoWeeksWithCount_ExpectIntervalAndCount()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("start", "2026-12-01T10:00"),
                new AgentActionArgument("end", "2026-12-01T11:00"),
                new AgentActionArgument("repeat", "weekly"),
                new AgentActionArgument("repeatInterval", "2"),
                new AgentActionArgument("repeatCount", "5")),
            MeetingLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Повторение</th><td>Раз в 2 нед.</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Количество встреч</th><td>5</td></tr>", rich);
    }

    [Fact]
    public static void Build_SingleMeeting_ExpectDateAndTimeInsteadOfStartAndEnd()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Тест"),
                new AgentActionArgument("start", "2026-12-02T16:00:00"),
                new AgentActionArgument("end", "2026-12-02T17:00:00")),
            MeetingLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Дата</th><td>2 декабря 2026, среда</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Время</th><td>16:00–17:00</td></tr>", rich);
        Assert.DoesNotContain("Начало серии", rich);
    }

    [Fact]
    public static void Build_MeetingArguments_ExpectLocalizedLabelsAndValues()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["PreviewHint"] = "Проверьте параметры.",
                ["Title_create_meeting"] = "Создать встречу",
                ["Arg_create_meeting_attendees"] = "Участники",
                ["Arg_create_meeting_isOnlineMeeting"] = "Ссылка Teams",
                ["Value_true"] = "Да"
            });

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("attendees", "anna@example.com, petr@example.com"),
                new AgentActionArgument("isOnlineMeeting", "true")),
            localizer,
            "ru");

        Assert.Equal(
            "<p><b>Создать встречу</b></p><table compact>" +
            "<tr><th align=\"left\">Участники</th><td>anna@example.com, petr@example.com</td></tr>" +
            "<tr><th align=\"left\">Ссылка Teams</th><td>Да</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_CreateMeetingInNamedTimeZone_ExpectTimeWithZone()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Sync"),
                new AgentActionArgument("start", "2026-12-04T15:00:00+03:00"),
                new AgentActionArgument("end", "2026-12-04T15:30:00+03:00")),
            MeetingLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Время</th><td>15:00–15:30 (UTC+3)</td></tr>", rich);
    }

    [Fact]
    public static void Build_CreateMeetingInUserTimeZone_ExpectTimeWithoutZone()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Sync"),
                new AgentActionArgument("start", "2026-12-04T15:00:00"),
                new AgentActionArgument("end", "2026-12-04T15:30:00")),
            MeetingLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Время</th><td>15:00–15:30</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateMeetingStartInNamedTimeZone_ExpectNewTimeWithZone()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", KnownMeeting(), new AgentActionArgument("start", "2026-12-08T15:00:00+02:00")),
            MeetingChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Время</th><td><s>13:30–14:00</s><br>15:00–15:30 (UTC+2)</td></tr>", rich);
    }

    [Fact]
    public static void Build_CreateMeetingInNamedTimeZoneOfUnknownUser_ExpectTimeAndZoneOfMeeting()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Series"),
                new AgentActionArgument("start", "2026-12-04T13:30"),
                new AgentActionArgument("end", "2026-12-04T14:00"),
                new AgentActionArgument("timeZone", "Asia/Jerusalem")),
            MeetingLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Время</th><td>13:30–14:00 (Jerusalem, UTC+2)</td></tr>", rich);
        Assert.DoesNotContain("У меня", rich);
    }

    [Fact]
    public static void Build_UpdateSeriesTimeInUserTimeZoneNamed_ExpectNoTimeZoneRows()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("startTime", "14:30"),
                new AgentActionArgument("timeZone", "Europe/Moscow")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Время</th><td><s>13:30–14:00</s><br>14:30–15:00</td></tr>", rich);
        Assert.DoesNotContain("У меня", rich);
        Assert.DoesNotContain("Europe/Moscow", rich);
        Assert.StartsWith("<p><b>Изменить серию встреч</b></p>", rich);
    }

    [Fact]
    public static void Build_UpdateSeriesInMoscowByUserInIsrael_ExpectMoscowTimeAndMyTimeStruckOut()
    {
        var series = new AgentActionArgument("meetingId", "AAMk...", "X5. Daily (2026-10-26 11:00)")
        {
            Details =
            [
                new("subject", "X5. Daily"),
                new("start", "2026-10-26T11:00:00+02:00"),
                new("end", "2026-10-26T11:30:00+02:00")
            ]
        };

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                series,
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("startTime", "12:05"),
                new AgentActionArgument("timeZone", "Europe/Moscow")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains(
            "<tr><th align=\"left\">Время</th><td><s>12:00–12:30 (Москва, UTC+3)</s><br>12:05–12:35 (Москва, UTC+3)</td></tr>" +
            "<tr><th align=\"left\">У меня</th><td><s>11:00–11:30</s><br>11:05–11:35</td></tr>",
            rich);
    }

    [Fact]
    public static void Build_UpdateMeetingSetInMoscowWithoutNamedZone_ExpectMoscowTimeAndMyTime()
    {
        var meeting = new AgentActionArgument("meetingId", "AAMk...", "Sync (2026-12-04 11:00)")
        {
            Details =
            [
                new("subject", "Sync"),
                new("start", "2026-12-04T11:00:00+02:00"),
                new("end", "2026-12-04T11:30:00+02:00"),
                new("originalTimeZone", "Europe/Moscow")
            ]
        };

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", meeting, new AgentActionArgument("start", "2026-12-04T13:00")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains(
            "<tr><th align=\"left\">Время</th><td><s>12:00–12:30 (Москва, UTC+3)</s><br>14:00–14:30 (Москва, UTC+3)</td></tr>" +
            "<tr><th align=\"left\">У меня</th><td><s>11:00–11:30</s><br>13:00–13:30</td></tr>",
            rich);
        Assert.DoesNotContain("originalTimeZone", rich);
    }

    [Fact]
    public static void Build_CreateMeetingInMoscowByUserInIsrael_ExpectMoscowTimeZoneAndMyTime()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["Title_create_meeting"] = "Создать встречу",
                ["Title_create_meeting_series"] = "Создать серию встреч",
                ["Arg_create_meeting_time"] = "Время",
                ["Arg_create_meeting_seriesStart"] = "Начало серии",
                ["Arg_create_meeting_myTime"] = "У меня",
                ["TimeZone_Europe/Moscow"] = "Москва"
            });

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "create_meeting",
                new AgentActionArgument("subject", "Sync"),
                new AgentActionArgument("start", "2026-12-04T12:30"),
                new AgentActionArgument("end", "2026-12-04T13:00"),
                new AgentActionArgument("timeZone", "Europe/Moscow") { Details = [new("userTimeZone", "Asia/Jerusalem")] },
                new AgentActionArgument("repeat", "weekly"),
                new AgentActionArgument("repeatUntil", "2027-12-31")),
            localizer,
            "ru");

        Assert.StartsWith("<p><b>Создать серию встреч</b></p>", rich);
        Assert.Contains(
            "<tr><th align=\"left\">Время</th><td>12:30–13:00 (Москва, UTC+3)</td></tr>" +
            "<tr><th align=\"left\">У меня</th><td>11:30–12:00</td></tr>",
            rich);
    }

    [Theory]
    [InlineData("2026-12-04T15:00:00+03:00", " (UTC+3)")]
    [InlineData("2026-12-04T15:00+05:30", " (UTC+5:30)")]
    [InlineData("2026-12-04T15:00:00-04:00", " (UTC-4)")]
    [InlineData("2026-12-04T15:00:00Z", " (UTC)")]
    [InlineData("2026-12-04T15:00:00+00:00", " (UTC)")]
    [InlineData("2026-12-04T15:00:00", "")]
    [InlineData("2026-12-04", "")]
    [InlineData(null, "")]
    public static void FormatZone_ExpectOffsetOfNamedTimeZoneOnly(string? value, string expected)
        =>
        Assert.Equal(expected, AgentMeetingPreview.FormatZone(value));

    [Fact]
    public static void Build_UpdateMeetingText_ExpectOldTextStruckOutOnlyWhenTextChanges()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["Title_update_meeting"] = "Изменить встречу",
                ["Arg_update_meeting_description"] = "Описание",
                ["Arg_update_meeting_subject"] = "Тема"
            });

        AgentActionArgument Meeting()
            =>
            new("meetingId", "AAMk...", "X5 Demo (2026-12-04 15:30)")
            {
                Details =
                [
                    new("subject", "X5 Demo"),
                    new("start", "2026-12-04T15:30:00+02:00"),
                    new("end", "2026-12-04T16:30:00+02:00"),
                    new("description", "Ссылка на собрание: https://x5group.ktalk.ru/")
                ]
            };

        var (changed, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", Meeting(), new AgentActionArgument("description", "Ссылка на собрание: https://x5group.ktalk.ru/ol8qmrv5ii1t")),
            localizer,
            "ru");

        Assert.Contains("<th align=\"left\">Описание</th><td><s>Ссылка на собрание: https://x5group.ktalk.ru/</s><br>", changed);

        var (other, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", Meeting(), new AgentActionArgument("subject", "X5. Demo")),
            localizer,
            "ru");

        Assert.DoesNotContain("Описание", other);
        Assert.DoesNotContain("Ссылка Teams", other);
    }

    [Fact]
    public static void Build_UpdateMeetingWithoutTeams_ExpectOldTeamsValueStruckOut()
    {
        var localizer = new DictionaryLocalizer(
            new()
            {
                ["Title_update_meeting"] = "Изменить встречу",
                ["Arg_update_meeting_isOnlineMeeting"] = "Ссылка Teams",
                ["Value_true"] = "Да",
                ["Value_false"] = "Нет"
            });

        var meeting = new AgentActionArgument("meetingId", "AAMk...", "X5 Demo (2026-12-04 15:30)")
        {
            Details =
            [
                new("subject", "X5 Demo"),
                new("start", "2026-12-04T15:30:00+02:00"),
                new("end", "2026-12-04T16:30:00+02:00"),
                new("isOnlineMeeting", "true")
            ]
        };

        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction("update_meeting", meeting, new AgentActionArgument("isOnlineMeeting", "false")), localizer, "ru");

        Assert.Contains("<tr><th align=\"left\">Ссылка Teams</th><td><s>Да</s><br>Нет</td></tr>", rich);
    }

    [Fact]
    public static void EntityCache_MeetingSetInMoscowForUserInIsrael_ExpectUserTimeZoneNotTheMeetingOne()
    {
        var cache = new AgentEntityCache();
        var meetingId = "AAMkAGI2TG93AAA=" + new string('m', 120);

        cache.Remember(
            15,
            $$$"""{"id":"{{{meetingId}}}","name":"X5. Daily (2026-10-26 11:00)","subject":"X5. Daily","start":"2026-10-26T11:00:00+02:00","end":"2026-10-26T11:30:00+02:00","timeZone":"Asia/Jerusalem","utcOffset":"UTC+2","original":{"timeZone":"Europe/Moscow","utcOffset":"UTC+3","start":"2026-10-26T12:00:00+03:00","end":"2026-10-26T12:30:00+03:00"}}""");

        Assert.Equal("Asia/Jerusalem", cache.FindUserTimeZone(15));
    }

    [Fact]
    public static void EntityCache_SeriesFromGetMeetingThenListMeetings_ExpectSeriesRuleKept()
    {
        var cache = new AgentEntityCache();
        var meetingId = "AAMkAGI2TG93AAA=" + new string('s', 120);

        cache.Remember(
            15,
            $$$"""{"id":"{{{meetingId}}}","name":"Series (2026-12-04 13:30)","subject":"Series","start":"2026-12-04T13:30:00+03:00","end":"2026-12-04T14:00:00+03:00","series":{"repeat":"weekly","interval":1,"daysOfWeek":["Friday"],"startDate":"2026-12-04","endDate":"2027-12-31"}}""");
        cache.Remember(
            15,
            $$"""{"meetings":[{"id":"{{meetingId}}","name":"Series (2026-12-04 13:30)","subject":"Series","start":"2026-12-04T13:30:00+03:00","end":"2026-12-04T14:00:00+03:00"}]}""");

        var details = cache.Find(15, meetingId)?.Details ?? [];
        Assert.Equal(
            ["subject:Series", "start:2026-12-04T13:30:00+03:00", "end:2026-12-04T14:00:00+03:00",
             "repeat:weekly", "repeatDays:friday", "repeatInterval:1", "repeatUntil:2027-12-31"],
            details.Select(static detail => detail.Name + ":" + detail.Value));
    }

    private static readonly DictionaryLocalizer SeriesChangeLocalizer = new(
        new()
        {
            ["PreviewHint"] = "Проверьте параметры.",
            ["Title_update_meeting"] = "Изменить встречу",
            ["Title_update_meeting_series"] = "Изменить серию встреч",
            ["Arg_update_meeting_myTime"] = "У меня",
            ["TimeZone_Europe/Moscow"] = "Москва",
            ["TimeInZone"] = "{0} по {1}",
            ["Arg_scope"] = "Что меняем",
            ["Arg_date"] = "Дата",
            ["Arg_update_meeting_subject"] = "Тема",
            ["Arg_update_meeting_time"] = "Время",
            ["Arg_update_meeting_repeat"] = "Повторение",
            ["Arg_update_meeting_repeatDays"] = "Дни",
            ["Arg_update_meeting_repeatInterval"] = "Интервал",
            ["Arg_update_meeting_repeatUntil"] = "Конец серии",
            ["Arg_update_meeting_repeatCount"] = "Количество встреч",
            ["Value_series"] = "Вся серия",
            ["Value_weekly"] = "Каждую неделю",
            ["Value_daily"] = "Каждый день",
            ["Value_monthly"] = "Каждый месяц",
            ["Value_thursday"] = "четверг",
            ["WeekOfMonth_first_m"] = "первый",
            ["WeekOfMonth_last_f"] = "последняя",
            ["Gender_thursday"] = "m",
            ["Gender_friday"] = "f",
            ["RepeatEvery_weekly"] = "Раз в {0} нед.",
            ["Value_friday"] = "пятница",
            ["Value_monday"] = "понедельник"
        });

    private static AgentActionArgument KnownSeries(params AgentActionArgument[] series)
        =>
        new("meetingId", "AAMk...", "Тестовая серия (2026-12-04 13:30)")
        {
            Details =
            [
                new("subject", "Тестовая серия"),
                new("start", "2026-12-04T13:30:00+03:00"),
                new("end", "2026-12-04T14:00:00+03:00"),
                .. series
            ]
        };

    [Fact]
    public static void Build_UpdateSeriesIntervalAndEnd_ExpectOldRuleAndEndStruckOut()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(new("repeat", "weekly"), new("repeatDays", "friday"), new("repeatInterval", "1")),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeatDays", "friday"),
                new AgentActionArgument("repeatInterval", "2"),
                new AgentActionArgument("repeatUntil", "2027-12-31")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Equal(
            "<p><b>Изменить серию встреч</b></p><table compact>" +
            "<tr><th align=\"left\">Тема</th><td>Тестовая серия</td></tr>" +
            "<tr><th align=\"left\">Дата</th><td>4 декабря 2026, пятница</td></tr>" +
            "<tr><th align=\"left\">Время</th><td>13:30–14:00</td></tr>" +
            "<tr><th align=\"left\">Повторение</th><td><s>Каждую неделю: пятница</s><br>Раз в 2 нед.: пятница</td></tr>" +
            "<tr><th align=\"left\">Что меняем</th><td>Вся серия</td></tr>" +
            "<tr><th align=\"left\">Конец серии</th><td>31 декабря 2027, пятница</td></tr>" +
            "</table><p>Проверьте параметры.</p>",
            rich);
    }

    [Fact]
    public static void Build_UpdateSeriesEndByCount_ExpectOldEndDateNotShown()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(new("repeat", "weekly"), new("repeatDays", "friday"), new("repeatUntil", "2027-12-31")),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeatDays", "monday")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Повторение</th><td><s>Каждую неделю: пятница</s><br>Каждую неделю: понедельник</td></tr>", rich);
        Assert.Contains("<tr><th align=\"left\">Конец серии</th><td>31 декабря 2027, пятница</td></tr>", rich);

        var (byCount, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(new("repeat", "weekly"), new("repeatDays", "friday"), new("repeatUntil", "2027-12-31")),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeatCount", "10")),
            SeriesChangeLocalizer,
            "ru");

        Assert.DoesNotContain("Конец серии", byCount);
        Assert.Contains("<tr><th align=\"left\">Количество встреч</th><td>10</td></tr>", byCount);
    }

    [Fact]
    public static void Build_UpdateSeriesRepeatType_ExpectOldRuleStruckOutAndNewType()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(new("repeat", "weekly"), new("repeatDays", "friday"), new("repeatInterval", "2")),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeat", "daily")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Повторение</th><td><s>Раз в 2 нед.: пятница</s><br>Каждый день</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateSeriesToFirstThursdayOfMonth_ExpectOldRuleStruckOutAndNewRule()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(new("repeat", "monthly"), new("repeatDays", "friday"), new("repeatInterval", "1"), new("repeatWeekOfMonth", "last")),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeatWeekOfMonth", "first"),
                new AgentActionArgument("repeatDays", "thursday")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Повторение</th><td><s>Каждый месяц: последняя пятница</s><br>Каждый месяц: первый четверг</td></tr>", rich);
    }

    [Fact]
    public static void Build_UpdateSeriesWithoutKnownRule_ExpectValuesWithLabels()
    {
        var (rich, _) = AgentToolActionPreview.Build(
            CreateAction(
                "update_meeting",
                KnownSeries(),
                new AgentActionArgument("scope", "series"),
                new AgentActionArgument("repeatInterval", "2")),
            SeriesChangeLocalizer,
            "ru");

        Assert.Contains("<tr><th align=\"left\">Интервал</th><td>2</td></tr>", rich);
    }

    [Fact]
    public static void Build_AttendeesWithScheduleIcons_ExpectTranslatedNamesWithIcons()
    {
        var localizer = new DictionaryLocalizer(
            new() { ["PreviewHint"] = "Проверьте параметры.", ["Arg_create_meeting_attendees"] = "Участники", ["Value_me"] = "Я" });

        var action = CreateAction(
            "create_meeting", new AgentActionArgument("attendees", "me, anna@example.com", "me 🟡, Anna Test 🔴"));

        var (rich, fallback) = AgentToolActionPreview.Build(action, localizer, "ru");

        // The preview is HTML: an icon outside the basic plane is written as a character reference
        var expected = System.Net.WebUtility.HtmlEncode("Я 🟡, Anna Test 🔴");

        Assert.Contains($"<td>{expected}</td>", rich, StringComparison.Ordinal);
        Assert.Contains(expected, fallback, StringComparison.Ordinal);
    }

    private static AgentPendingAction CreateAction(string functionName, params AgentActionArgument[] arguments)
        =>
        new("id", new(15, 27), [new("Timesheet", functionName, "{}", arguments)], DateTimeOffset.MaxValue);

    private sealed class DictionaryLocalizer(Dictionary<string, string> values) : IStringLocalizer
    {
        public LocalizedString this[string name]
            =>
            values.TryGetValue(name, out var value) ? new(name, value, resourceNotFound: false) : new(name, name, resourceNotFound: true);

        public LocalizedString this[string name, params object[] arguments]
            =>
            new(name, string.Format(this[name].Value, arguments), this[name].ResourceNotFound);

        public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures)
            =>
            values.Select(static value => new LocalizedString(value.Key, value.Value));
    }
}

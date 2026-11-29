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

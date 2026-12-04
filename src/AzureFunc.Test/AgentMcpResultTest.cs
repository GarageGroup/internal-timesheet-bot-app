using System.IO.Pipelines;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

// Runs a real MCP server and client in memory and the tool through Semantic Kernel, the way the bot calls the calendar,
// so the names in a confirmation card are tested against the text the bot really gets
public static class AgentMcpResultTest
{
    private static readonly string MeetingId = "AAMkADRjZWQzMmRiLTE4ZWQtNGUyMi05ZDc2LTBiMWE2ZWQ2ZDg1NABGAAAAAABQ4UkBie2vTZEQ71EI2It1BwD9UnWyV6UAR4" + "x=";

    [Fact]
    public static async Task McpToolResult_ThroughSemanticKernel_ExpectMeetingNameAndPersonInEntityCache()
    {
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();

        var options = new McpServerOptions
        {
            ToolCollection =
            [
                McpServerTool.Create(
                    static () => new
                    {
                        timeZone = "Europe/Moscow",
                        meetings = new[]
                        {
                            new
                            {
                                id = MeetingId,
                                subject = "Test",
                                start = "2026-12-02T17:00:00+03:00",
                                end = "2026-12-02T17:30:00+03:00",
                                location = "Room 1",
                                project = new { id = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", type = "Opportunity", name = "AMBY. CRM" },
                                timesheetComment = "#Sync",
                                name = "Test (2026-12-02 17:00)"
                            }
                        }
                    },
                    new() { Name = "list_meetings" }),
                McpServerTool.Create(
                    static () => new[] { new { name = "Kristina Yakovleva", email = "kyakovleva@example.com" } },
                    new() { Name = "find_people" })
            ]
        };

        await using var server = McpServer.Create(
            new StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()), options);
        _ = server.RunAsync(TestContext.Current.CancellationToken);

        await using var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()),
            cancellationToken: TestContext.Current.CancellationToken);

        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var cache = new AgentEntityCache();

        foreach (var tool in tools)
        {
#pragma warning disable SKEXP0001
            var result = await tool.AsKernelFunction().InvokeAsync(new Kernel(), new KernelArguments(), TestContext.Current.CancellationToken);
#pragma warning restore SKEXP0001
            var text = result.ToString();
            TestContext.Current.SendDiagnosticMessage("{0}: {1}", tool.Name, text);
            cache.Remember(15, text);
        }

        Assert.Equal("Test (2026-12-02 17:00)", cache.FindDisplay(15, MeetingId));
        Assert.Equal("Kristina Yakovleva", cache.FindDisplay(15, "kyakovleva@example.com"));

        // The fields of the meeting are kept, so a change of it shows the old values
        Assert.Equal(
            [
                "subject=Test", "start=2026-12-02T17:00:00+03:00", "end=2026-12-02T17:30:00+03:00", "location=Room 1",
                "projectId=839bb7ea-6e1f-4ba0-a5fb-a63769a20e65|AMBY. CRM", "projectType=Opportunity", "timesheetComment=#Sync"
            ],
            cache.Find(15, MeetingId)?.Details?.Select(static detail => $"{detail.Name}={detail.Value}" + (detail.Display is null ? string.Empty : "|" + detail.Display)));
    }
}

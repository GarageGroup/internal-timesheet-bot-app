using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Timesheet.Test;

public static class AgentEntityStoreTest
{
    private const string OpportunityId = "b9d53417-9be1-f111-84e8-7ced8d15dc81";

    private const string TimesheetId = "27a82cb6-ee49-45a1-a623-75f9304ed000";

    private const string MeetingId = "AAMkADRjZWQzMmRiLTE4ZWQtNGUyMi05ZDc2LTBiMWE2ZWQ2ZDg1NABGAAAAAABQ4UkBie2vTZEQ71EI2It1BwD9/UnWyV6UAR4x=";

    private const string ToolResultJson =
        $$"""
        {
          "projects": [{"id":"{{OpportunityId}}","name":"Hyrding","type":"Opportunity","finProjectName":"Presale"}],
          "timesheets": [{"id":"{{TimesheetId}}","projectId":"{{OpportunityId}}","projectType":"Opportunity","projectName":"Hyrding","finProjectName":"Presale","duration":2,"date":"2026-12-01","description":"PoC activities"}],
          "meetings": [{"id":"{{MeetingId}}","name":"Sync (2026-12-02 17:00)"}],
          "people": [{"name":"Kristina Yakovleva","email":"KYakovleva@example.com"}]
        }
        """;

    [Fact]
    public static async Task FindAsync_ObjectWasRememberedByAnotherCache_ExpectObjectFromStore()
    {
        var store = new InMemoryAgentEntityStore();
        await new AgentEntityCache(store).RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);

        // Another cache is the bot after a restart or another instance of it
        var cache = new AgentEntityCache(store);

        var opportunity = await cache.FindAsync(15, OpportunityId.ToUpperInvariant(), TestContext.Current.CancellationToken);
        Assert.NotNull(opportunity);
        Assert.Equal("Hyrding", opportunity.Display);
        Assert.Equal("Presale", opportunity.FinProject);

        var timesheet = await cache.FindAsync(15, TimesheetId, TestContext.Current.CancellationToken);
        Assert.NotNull(timesheet?.Details);
        Assert.Equal(
            [
                new("date", "2026-12-01"),
                new("id", OpportunityId, "Hyrding"),
                new("type", "Opportunity"),
                new("finProject", "Presale"),
                new("duration", "2"),
                new("description", "PoC activities")
            ],
            timesheet.Details);

        Assert.Equal("Sync (2026-12-02 17:00)", await cache.FindDisplayAsync(15, MeetingId, TestContext.Current.CancellationToken));
        Assert.Equal("Kristina Yakovleva", await cache.FindDisplayAsync(15, "kyakovleva@example.com", TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task FindAsync_ObjectOfAnotherUser_ExpectNull()
    {
        var store = new InMemoryAgentEntityStore();
        await new AgentEntityCache(store).RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);

        Assert.Null(await new AgentEntityCache(store).FindAsync(16, OpportunityId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task FindAsync_ObjectFromStore_ExpectStoreIsRequestedOnce()
    {
        var store = new InMemoryAgentEntityStore();
        await new AgentEntityCache(store).RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);

        var cache = new AgentEntityCache(store);
        _ = await cache.FindAsync(15, OpportunityId, TestContext.Current.CancellationToken);
        _ = await cache.FindAsync(15, OpportunityId, TestContext.Current.CancellationToken);

        Assert.Equal([OpportunityId], store.RequestedIds);
    }

    [Theory]
    [InlineData("2026-12-01")]
    [InlineData("2")]
    [InlineData("Opportunity")]
    [InlineData("Estimation internal discussion with the whole team")]
    public static async Task FindAsync_ValueIsNotIdentifier_ExpectStoreIsNotRequested(string value)
    {
        var store = new InMemoryAgentEntityStore();

        Assert.Null(await new AgentEntityCache(store).FindAsync(15, value, TestContext.Current.CancellationToken));
        Assert.Empty(store.RequestedIds);
    }

    [Fact]
    public static async Task RememberAsync_SameResultTwice_ExpectObjectsAreSavedOnce()
    {
        var store = new InMemoryAgentEntityStore();
        var cache = new AgentEntityCache(store);

        await cache.RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);
        await cache.RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);
        Assert.Equal(1, store.SaveCount);

        // A renamed object is saved again
        await cache.RememberAsync(
            15, $$"""[{"id":"{{OpportunityId}}","name":"Hyrding 2","type":"Opportunity","finProjectName":"Presale"}]""", TestContext.Current.CancellationToken);
        Assert.Equal(2, store.SaveCount);

        Assert.Equal("Hyrding 2", await new AgentEntityCache(store).FindDisplayAsync(15, OpportunityId, TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task RememberAsync_StoreFails_ExpectObjectIsStillFoundInMemory()
    {
        var cache = new AgentEntityCache(new InMemoryAgentEntityStore { IsFailing = true });

        await cache.RememberAsync(15, ToolResultJson, TestContext.Current.CancellationToken);

        Assert.Equal("Hyrding", await cache.FindDisplayAsync(15, OpportunityId, TestContext.Current.CancellationToken));
        Assert.Null(await cache.FindAsync(15, "00000000-0000-0000-0000-000000000001", TestContext.Current.CancellationToken));
    }

    [Fact]
    public static void GetRowKey_AnyIdentifier_ExpectKeyAllowedInTable()
    {
        Assert.Equal(OpportunityId, TableAgentEntityStore.GetRowKey(OpportunityId.ToUpperInvariant()));

        var meetingKey = TableAgentEntityStore.GetRowKey(MeetingId);
        Assert.Equal(65, meetingKey.Length);
        Assert.All(meetingKey, static symbol => Assert.True(char.IsAsciiLetterOrDigit(symbol)));

        Assert.Equal(TableAgentEntityStore.GetRowKey("KYakovleva@example.com"), TableAgentEntityStore.GetRowKey("kyakovleva@example.com"));
    }
}

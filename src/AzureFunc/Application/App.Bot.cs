using System;
using GarageGroup.Infra;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.DependencyInjection;
using PrimeFuncPack;

namespace GarageGroup.Internal.Timesheet;

partial class Application
{
    [HttpFunction("HandleBotHttp", HttpMethodName.Post, Route = "message", AuthLevel = HttpAuthorizationLevel.Function)]
    internal static Dependency<IBotSignalHandler> UseBotSignal([DurableClient] this DurableTaskClient client)
        =>
        Dependency.Of(
            client)
        .UseOrchestrationEntityApi()
        .UseBotSignalHandler(
            BotEntityName);

    [EntityFunction("HandleBotEntity", EntityName = BotEntityName)]
    internal static Dependency<IBotWebHookHandler> UseBot()
        =>
        Dependency.From(
            ServiceProviderServiceExtensions.GetRequiredService<BotProvider>)
        .GetBotBuilder()
        .Next(
            UseCultureMiddleware())
        .UseCommands()
        .With(
            UseSignOutCommand())
        .With(
            "info", BotCommand.UseBotInfoCommand())
        .With(
            "logout", UseAgentSignOutCommand())
        .With(
            UseAgentToolActionCommand())
        .With(
            UseAgentMessageCommand())
        .With(
            UseWelcomeCommand())
        .With(
            UseAgentUnsupportedMessageCommand())
        .BuildWebHookHandler();

    private static Dependency<IChatMiddleware> UseCultureMiddleware()
        =>
        Dependency.From(
            ServiceProviderServiceExtensions.GetRequiredService<IUserAuthorizationApi>)
        .UseCultureMiddleware();

    private static Dependency<IChatCommand<SignOutCommandIn, Unit>> UseSignOutCommand()
        =>
        Dependency.From(
            ServiceProviderServiceExtensions.GetRequiredService<IUserAuthorizationApi>)
        .UseSignOutCommand();

    private static Dependency<IChatCommand<WelcomeCommandIn, Unit>> UseWelcomeCommand()
        =>
        Dependency.From(
            ServiceProviderServiceExtensions.GetRequiredService<WelcomeOption>)
        .UseWelcomeCommand();

    private static Dependency<IChatCommand<AgentMessageCommandIn, Unit>> UseAgentMessageCommand()
        =>
        Dependency.From(
            ServiceProviderServiceExtensions.GetRequiredService<IAgentVoiceFileApi>)
        .With(
            ServiceProviderServiceExtensions.GetRequiredService<AgentVoiceOption>)
        .With(
            ServiceProviderServiceExtensions.GetRequiredService<AgentChatFeature>)
        .UseAgentMessageCommand();

    private static Dependency<IChatCommand<AgentToolActionCommandIn, Unit>> UseAgentToolActionCommand()
        =>
        Dependency.From<IChatCommand<AgentToolActionCommandIn, Unit>>(
            static serviceProvider => new AgentToolActionCommand(serviceProvider.GetRequiredService<AgentChatFeature>()));

    private static Dependency<IChatCommand<AgentUnsupportedMessageCommandIn, Unit>> UseAgentUnsupportedMessageCommand()
        =>
        Dependency.Of<IChatCommand<AgentUnsupportedMessageCommandIn, Unit>>(new AgentUnsupportedMessageCommand());

    private static Dependency<IChatCommand<AgentSignOutCommandIn, Unit>> UseAgentSignOutCommand()
        =>
        Dependency.From<IChatCommand<AgentSignOutCommandIn, Unit>>(
            static serviceProvider => new AgentSignOutCommand(
                serviceProvider.GetRequiredService<AgentChatFeature>(),
                serviceProvider.GetRequiredService<IUserAuthorizationApi>()));
}

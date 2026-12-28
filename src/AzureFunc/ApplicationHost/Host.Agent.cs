using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Core;
using Azure.Data.Tables;
using Azure.Identity;
using Azure.Storage.Blobs;
using GarageGroup.Infra;
using GarageGroup.Infra.Telegram.Bot;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel.Connectors.AzureOpenAI;

namespace GarageGroup.Internal.Timesheet;

partial class ApplicationHost
{
    internal static IServiceCollection RegisterAgent(this IServiceCollection services)
        =>
        services
        .AddSingleton(static serviceProvider => AgentOptionReader.Read(serviceProvider.GetRequiredService<IConfiguration>()))
        .AddSingleton(ResolveAgentSignInRuntime)
        .AddSingleton<IAgentUserTokenProvider>(
            static serviceProvider => serviceProvider.GetRequiredService<AgentSignInRuntime>().Service is AgentSignInService service
                ? service
                : new MissingAgentUserTokenProvider())
        .AddSingleton<IAgentScheduledRequestStore>(ResolveAgentScheduledRequestStore)
        .AddSingleton<IAgentHistoryStore>(ResolveAgentHistoryStore)
        .AddScoped<IAgentScheduledRequestSender>(static services => new AgentScheduledRequestSender(
            services.GetRequiredService<BotProvider>().BotApi,
            services.GetRequiredService<ILogger<AgentScheduledRequestSender>>()))
        .AddScoped<IAgentScheduledRequestRunner>(static services => new AgentScheduledRequestRunner(
            services.GetRequiredService<AgentChatFeature>().Service,
            services.GetRequiredService<IAgentScheduledRequestSender>(),
            services.GetRequiredService<IAgentScheduledRequestStore>(),
            services.GetRequiredService<IAgentHistoryStore>(),
            services.GetRequiredService<AgentOption>().Message,
            services.GetRequiredService<ILogger<AgentScheduledRequestRunner>>()))
        .AddScoped<IAgentScheduledRequestDispatcher>(static services => new AgentScheduledRequestDispatcher(
            services.GetRequiredService<IAgentScheduledRequestStore>(),
            services.GetRequiredService<IAgentScheduledRequestRunner>(),
            TimeProvider.System,
            services.GetRequiredService<ILogger<AgentScheduledRequestDispatcher>>()))
        .AddSingleton(ResolveYandexConnectRuntime)
        .AddSingleton(static serviceProvider => new YandexConnectService(
            serviceProvider.GetRequiredService<AgentOption>().Yandex,
            serviceProvider.GetRequiredService<ILogger<YandexConnectService>>(),
            serviceProvider.GetRequiredService<YandexConnectRuntime>().Store))
        .AddSingleton(ResolveAgentChatFeature)
        .AddSingleton(ResolveAgentServiceHealthPing)
        .AddSingleton(ResolveAgentChatModelHealthPing);

    private static YandexConnectRuntime ResolveYandexConnectRuntime(IServiceProvider serviceProvider)
    {
        var option = serviceProvider.GetRequiredService<AgentOption>();
        if (option.Yandex?.Connect is not { } connect)
        {
            return new(null);
        }

        var encryptionKey = option.SignIn?.TokenEncryptionKey ?? throw new InvalidOperationException(
            "Agent:SignIn:TokenEncryptionKey must be configured when Agent:Yandex:Connect is enabled.");
        return new(new YandexConnectStore(connect, new TableClient(option.Storage.ConnectionString, YandexConnectStore.TableName),
            new AesGcmAgentTokenProtector(encryptionKey)));
    }

    private static IAgentScheduledRequestStore ResolveAgentScheduledRequestStore(IServiceProvider serviceProvider)
    {
        var storage = serviceProvider.GetRequiredService<AgentOption>().Storage;
        return new TableAgentScheduledRequestStore(
            new TableClient(storage.ConnectionString, storage.ScheduledRequestTableName),
            serviceProvider.GetRequiredService<ILogger<TableAgentScheduledRequestStore>>());
    }

    private static IAgentHistoryStore ResolveAgentHistoryStore(IServiceProvider serviceProvider)
    {
        var storage = serviceProvider.GetRequiredService<AgentOption>().Storage;
        return new TableAgentHistoryStore(
            new TableClient(storage.ConnectionString, storage.ConversationTableName), TimeProvider.System);
    }

    // The services the agent cannot answer without: the Timesheet API and the specification of every required tool.
    // Optional tools are not checked: the agent works without them, so their failure must not fail the health check
    private static AgentHttpHealthPing ResolveAgentServiceHealthPing(IServiceProvider serviceProvider)
    {
        var option = serviceProvider.GetRequiredService<AgentOption>();
        var targets = new List<AgentHttpHealthTarget>();

        if (option.Health.TimesheetUrl is not null)
        {
            targets.Add(new("Timesheet API", option.Health.TimesheetUrl, option.Health.SubscriptionKey, IsHealthCheck: true));
        }

        foreach (var tool in option.Tools)
        {
            if (tool.Type is AgentToolType.OpenApi && tool.IsOptional is false)
            {
                targets.Add(new($"{tool.Name} specification", tool.Url, tool.SpecificationSubscriptionKey, IsHealthCheck: false));
            }
        }

        var httpClient = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        return new(httpClient, targets);
    }

    private static AgentChatModelHealthPing ResolveAgentChatModelHealthPing(IServiceProvider serviceProvider)
    {
        var option = serviceProvider.GetRequiredService<AgentOption>();
        return new(new FoundryAgentKernelFactory(option.Foundry, CreateFoundryCredential(option.Foundry)), TimeProvider.System);
    }

    private static AgentSignInRuntime ResolveAgentSignInRuntime(IServiceProvider serviceProvider)
    {
        var option = serviceProvider.GetRequiredService<AgentOption>();
        var signInAudience = Array.Find(option.Tools, static tool => string.IsNullOrEmpty(tool.Audience) is false)?.Audience;

        if (option.SignIn is not AgentSignInOption signIn || signInAudience is null)
        {
            return new(Service: null);
        }

        var tokenClient = new EntraTokenClient(
            httpClient: new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
            {
                Timeout = TimeSpan.FromSeconds(30)
            },
            option: signIn,
            clientAssertionProvider: CreateClientAssertionProvider(signIn),
            logger: serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<EntraTokenClient>());

        var service = new AgentSignInService(
            option: signIn,
            signInAudience: signInAudience,
            store: new TableAgentSignInStore(new TableClient(option.Storage.ConnectionString, signIn.TableName)),
            tokenClient: tokenClient,
            protector: new AesGcmAgentTokenProtector(signIn.TokenEncryptionKey),
            userBinder: new ScopedAgentUserBinder(serviceProvider.GetRequiredService<IServiceScopeFactory>()),
            timeProvider: TimeProvider.System,
            logger: serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<AgentSignInService>());

        return new(service);
    }

    // A local run authenticates the sign-in application with a client secret, so no Managed Identity is needed there
    private static Func<CancellationToken, ValueTask<string>>? CreateClientAssertionProvider(AgentSignInOption signIn)
    {
        if (string.IsNullOrEmpty(signIn.ClientSecret) is false)
        {
            return null;
        }

        if (string.IsNullOrEmpty(signIn.ManagedIdentityClientId))
        {
            throw new InvalidOperationException(
                "Agent:SignIn:ManagedIdentityClientId, Agent:Foundry:ManagedIdentityClientId or Agent:SignIn:ClientSecret must be specified.");
        }

        var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(signIn.ManagedIdentityClientId));

        return async cancellationToken =>
        {
            var assertion = await credential.GetTokenAsync(new([EntraTokenClient.ClientAssertionScope]), cancellationToken).ConfigureAwait(false);
            return assertion.Token;
        };
    }

    // The sign-in service is a singleton, while the Dataverse API is registered per scope
    private sealed class ScopedAgentUserBinder(IServiceScopeFactory scopeFactory) : IAgentUserBinder
    {
        public async ValueTask<AgentUserBindingStatus> BindAsync(AgentUserBindingIn input, CancellationToken cancellationToken)
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            var dataverseApi = scope.ServiceProvider.GetRequiredService<IDataverseApiClient>();

            var binder = new DataverseAgentUserBinder(
                entityGetApi: dataverseApi,
                entitySetGetApi: dataverseApi,
                entityUpdateApi: dataverseApi,
                botApi: scope.ServiceProvider.GetRequiredService<BotProvider>().BotApi);

            return await binder.BindAsync(input, cancellationToken).ConfigureAwait(false);
        }
    }

    private static AgentChatFeature ResolveAgentChatFeature(IServiceProvider serviceProvider)
    {
        var option = serviceProvider.GetRequiredService<AgentOption>();
        if (string.IsNullOrWhiteSpace(option.Storage.ConnectionString))
        {
            throw new InvalidOperationException("Agent:Storage:ConnectionString or AzureWebJobsStorage must be specified.");
        }

        var timeProvider = TimeProvider.System;

        var toolLoader = new AgentToolLoader(
            tools: option.Tools,
            primaryHandler: new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(5)
            },
            tokenProvider: serviceProvider.GetRequiredService<IAgentUserTokenProvider>(),
            loggerFactory: serviceProvider.GetRequiredService<ILoggerFactory>(),
            timeProvider: timeProvider);

        var noConfirmationFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var userSettingsFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in option.Tools)
        {
            foreach (var operation in tool.NoConfirmationOperations)
            {
                _ = noConfirmationFunctions.Add(AgentToolInvocationFilter.GetKey(tool.Name, operation));
            }

            foreach (var operation in tool.UserSettingsOperations)
            {
                _ = userSettingsFunctions.Add(AgentToolInvocationFilter.GetKey(tool.Name, operation));
            }
        }

        var foundryCredential = CreateFoundryCredential(option.Foundry);

        var userRuleStore = new TableAgentUserRuleStore(
            new TableClient(option.Storage.ConnectionString, option.Storage.UserRuleTableName));

        var chatService = new AgentChatService(
            kernelFactory: new FoundryAgentKernelFactory(option.Foundry, foundryCredential),
            toolLoader: toolLoader,
            historyStore: serviceProvider.GetRequiredService<IAgentHistoryStore>(),
            actionStore: new TableAgentActionStore(
                new TableClient(option.Storage.ConnectionString, option.Storage.ActionTableName)),
            entityCache: new AgentEntityCache(
                new TableAgentEntityStore(new TableClient(option.Storage.ConnectionString, option.Storage.EntityTableName)),
                serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<AgentEntityCache>()),
            promptProvider: new(CreatePromptSource(option, serviceProvider, timeProvider), option.Message.TimeZone, timeProvider, new PackagedAgentRulesSource()),
            option: new(option.Message, noConfirmationFunctions, option.Message.ActionTtl)
            {
                UserSettingsFunctions = userSettingsFunctions
            },
            timeProvider: timeProvider,
            logger: serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<AgentChatService>(),
            userRuleStore: userRuleStore,
            scheduledRequestStore: serviceProvider.GetRequiredService<IAgentScheduledRequestStore>());

#pragma warning disable SKEXP0010
        var voiceTranscriber = option.Voice is null
            ? null
            : new AgentVoiceTranscriber(
                new AzureOpenAIAudioToTextService(
                    option.Voice.DeploymentName, option.Voice.Endpoint.AbsoluteUri, foundryCredential, option.Voice.ModelId));
#pragma warning restore SKEXP0010

        return new(chatService)
        {
            SignIn = serviceProvider.GetRequiredService<AgentSignInRuntime>().Service,
            Voice = voiceTranscriber,
            UserRules = userRuleStore
        };
    }

    // The prompt blob overrides the packaged prompt. A missing blob or container means that the packaged prompt is used
    private static BlobAgentPromptSource CreatePromptSource(AgentOption option, IServiceProvider serviceProvider, TimeProvider timeProvider)
    {
        var blobClient = new BlobClient(option.Storage.ConnectionString, option.Prompt.ContainerName, option.Prompt.BlobName);

        return new(
            download: async cancellationToken =>
            {
                try
                {
                    var response = await blobClient.DownloadContentAsync(cancellationToken).ConfigureAwait(false);
                    return response.Value.Content.ToString();
                }
                catch (RequestFailedException exception) when (exception.Status is 404)
                {
                    return null;
                }
            },
            packagedTemplate: AgentPromptProvider.ReadPackagedTemplate(),
            cacheDuration: option.Prompt.CacheDuration,
            timeProvider: timeProvider,
            logger: serviceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<BlobAgentPromptSource>());
    }

    private static TokenCredential CreateFoundryCredential(AgentFoundryOption option)
        =>
        string.IsNullOrEmpty(option.ManagedIdentityClientId)
            ? new DefaultAzureCredential()
            : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(option.ManagedIdentityClientId));
}

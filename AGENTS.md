# Instructions for coding agents

Timesheet Bot is a Telegram bot on Azure Functions (.NET 10, isolated worker). An in-bot agent
(Semantic Kernel with a model in Azure AI Foundry) answers the user in the chat and calls tools:
the Timesheet API, the Outlook calendar MCP server and the production calendar API.

## Layout

- `src/AzureFunc/Agent/` — the agent: chat, tools, sign-in, storage, voice, health checks.
- `src/AzureFunc/Logic.*/` — bot commands, one folder per command.
- `src/AzureFunc/Application*/` — function endpoints and dependency wiring.
- `src/AzureFunc/Prompts/` — the system prompt and the timesheet rules of the agent.
- `src/AzureFunc/Resources/` — user-facing texts: `Name.resx` (English) with `Name.ru.resx` (Russian).
- `src/AzureFunc.Test/` — xUnit v3 tests.
- `.infra/`, `.github/` — infrastructure and CI. The maintainer changes them, not an agent run.

## Build and test

```bash
dotnet restore Internal.Timesheet.Bot.slnx
dotnet build Internal.Timesheet.Bot.slnx --no-restore
dotnet test src/AzureFunc.Test --no-restore
```

In the CI sandbox the solution is already restored and built, and there is no network and no sockets.
`dotnet test` does not work there, because it talks to the test process through a socket.
Build the test project and run its assembly directly:

```bash
dotnet build src/AzureFunc.Test --no-restore -m:1
dotnet src/AzureFunc.Test/bin/Debug/net10.0/GarageGroup.Internal.Timesheet.AzureFunc.Test.dll
```

One test class: add `-class GarageGroup.Internal.Timesheet.Test.AgentToolLoaderTest` to the second command.

Always pass `--no-restore`. Run the tests and make them pass before you finish. If the sandbox blocks
the run, say so in the final summary: do not report tests as passed when they did not run.
Warnings are errors, and nullable reference types are on.

## Code conventions

- All production code is in the namespace `GarageGroup.Internal.Timesheet`, tests are in
  `GarageGroup.Internal.Timesheet.Test`, whatever the folder.
- Types are `internal` and `sealed` or `static` unless there is a reason. Tests see internals.
- Follow the style of the neighbouring files: `is false` instead of `!`, target-typed `new()`,
  `static` lambdas, a blank line between members.
- Settings are read in `AgentOptionReader`. A wrong or half-set setting throws
  `InvalidOperationException` with a message that names the setting. Do not skip it silently.
- A new user-facing text goes to both the `.resx` and the `.ru.resx` file.
- Do not add or update NuGet packages.

## Test conventions

- A test class is `public static`, named `<Subject>Test`. A test is named
  `Method_Condition_ExpectResult`.
- No mocking library. Use the hand-written fakes in the test project (`InMemory*`, `Fake*`)
  and a fake `HttpMessageHandler` for HTTP.
- Use synthetic data only: no real names, tokens, keys or addresses of real services.
- Do not weaken or disable a test to make it pass.
- Do not change production code only to satisfy a test. If a test fails, find out which side is wrong.
  Example: Semantic Kernel builds the HTTP method as `Get`, so compare methods as `HttpMethod`
  values, not as strings.

## Prompts

`Prompts/AgentSystem.md` is published to Blob Storage on deployment and changes the behaviour of the
bot for every user. Change only the part the task asks for, keep the existing rules, and write an
instruction for a tool so that it applies only when the tool is connected.

## Out of scope for an agent run

Secrets, app settings, `.infra/`, `.github/`, project files, deployment. If the task needs one of them,
do the code part and say what is left for the maintainer.

## Commits and pull requests

A commit message is one English sentence in the imperative that says what changes for the user or the
system, for example `Load the production calendar specification from APIM`. A human reviews and merges.

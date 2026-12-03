using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.SemanticKernel;

namespace GarageGroup.Internal.Timesheet;

internal sealed class AgentToolSet(IReadOnlyList<KernelPlugin> plugins, IReadOnlyList<IAsyncDisposable> resources) : IAsyncDisposable
{
    public IReadOnlyList<KernelPlugin> Plugins { get; } = plugins;

    // Returns the same tools with one more plugin. The resources are released by the returned set
    public AgentToolSet With(KernelPlugin plugin)
        =>
        new([.. Plugins, plugin], resources);

    public async ValueTask DisposeAsync()
    {
        foreach (var resource in resources)
        {
            await resource.DisposeAsync().ConfigureAwait(false);
        }
    }
}

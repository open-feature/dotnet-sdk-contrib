using System;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Model;
using Value = OpenFeature.Model.Value;

namespace OpenFeature.Providers.Flagd.Resolver;

internal interface Resolver
{
    event EventHandler<FlagdProviderEvent> ProviderEvent;

    Task Init(CancellationToken cancellationToken = default);

    Task Shutdown(CancellationToken cancellationToken = default);

    Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue,
        EvaluationContext context = null, CancellationToken cancellationToken = default);

    Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue,
        EvaluationContext context = null, CancellationToken cancellationToken = default);

    Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue,
        EvaluationContext context = null, CancellationToken cancellationToken = default);

    Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue,
        EvaluationContext context = null, CancellationToken cancellationToken = default);

    Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue,
        EvaluationContext context = null, CancellationToken cancellationToken = default);
}

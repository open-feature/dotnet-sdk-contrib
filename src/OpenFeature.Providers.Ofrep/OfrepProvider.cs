using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenFeature.Constant;
using OpenFeature.Model;
using OpenFeature.Providers.Ofrep.Client;
using OpenFeature.Providers.Ofrep.Client.Constants;
using OpenFeature.Providers.Ofrep.Configuration;
using OpenFeature.Providers.Ofrep.Extensions;

namespace OpenFeature.Providers.Ofrep;

/// <summary>
/// OFREPProvider is the .NET provider implementation for the OpenFeature REST
/// Evaluation Protocol.
/// </summary>
public sealed class OfrepProvider : FeatureProvider, IDisposable
{
    private readonly IOfrepClient _client;

    private const string Name = "OpenFeature Remote Evaluation Protocol Server";
    private bool _disposed;

    /// <summary>
    /// Creates new instance of <see cref="OfrepProvider"/> using environment variables for configuration.
    /// </summary>
    /// <param name="logger">Optional logger for warnings about malformed environment variable values.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when the OFREP_ENDPOINT environment variable is not set, empty, or not a valid absolute URI.
    /// </exception>
    /// <remarks>
    /// Reads configuration from the following environment variables:
    /// <list type="bullet">
    /// <item><description>OFREP_ENDPOINT (required): The OFREP server endpoint URL.</description></item>
    /// <item><description>OFREP_HEADERS (optional): HTTP headers in format "Key1=Value1,Key2=Value2".</description></item>
    /// <item><description>OFREP_TIMEOUT_MS (optional): Request timeout in milliseconds.</description></item>
    /// </list>
    /// </remarks>
    public OfrepProvider(ILogger<OfrepProvider> logger)
        : this(OfrepOptions.FromEnvironment(logger), null)
    {
    }

    /// <summary>
    /// Creates new instance of <see cref="OfrepProvider"/> using environment variables for configuration.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// Thrown when the OFREP_ENDPOINT environment variable is not set, empty, or not a valid absolute URI.
    /// </exception>
    /// <remarks>
    /// Reads configuration from the following environment variables:
    /// <list type="bullet">
    /// <item><description>OFREP_ENDPOINT (required): The OFREP server endpoint URL.</description></item>
    /// <item><description>OFREP_HEADERS (optional): HTTP headers in format "Key1=Value1,Key2=Value2".</description></item>
    /// <item><description>OFREP_TIMEOUT_MS (optional): Request timeout in milliseconds.</description></item>
    /// </list>
    /// </remarks>
    public OfrepProvider()
    : this(OfrepOptions.FromEnvironment(null), null)
    {
    }

    /// <summary>
    /// Creates new instance of <see cref="OfrepProvider"/>
    /// </summary>
    /// <param name="configuration">The OFREP provider configuration.</param>
    public OfrepProvider(OfrepOptions configuration)
        : this(configuration, null)
    {
    }

    /// <summary>
    /// Creates new instance of <see cref="OfrepProvider"/>
    /// </summary>
    /// <param name="configuration">The OFREP provider configuration.</param>
    /// <param name="timeProvider">The time provider for time-related operations. Defaults to TimeProvider.System.</param>
    public OfrepProvider(OfrepOptions configuration, TimeProvider? timeProvider)
    {
        if (configuration == null)
        {
            throw new ArgumentNullException(nameof(configuration));
        }

        this._client = new OfrepClient(configuration, timeProvider: timeProvider);
        this._client.ConfigurationChanged += this.OnConfigurationChanged;
    }

    /// <summary>
    /// Creates new instance of <see cref="OfrepProvider"/> with a pre-constructed client.
    /// </summary>
    /// <param name="client">The OFREP client.</param>
    internal OfrepProvider(IOfrepClient client)
    {
        this._client = client ?? throw new ArgumentNullException(nameof(client));
        this._client.ConfigurationChanged += this.OnConfigurationChanged;
    }

    /// <inheritdoc/>
    public override Task InitializeAsync(EvaluationContext context, CancellationToken cancellationToken = default)
    {
        // Flags are evaluated on demand, so the provider is ready without waiting for the event streams.
        this._client.StartEventStreams(context);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        this.Dispose();

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public override Metadata GetMetadata() => new(Name);

    /// <summary>
    /// Disposes the OFREP provider and releases any resources.
    /// </summary>
    public void Dispose()
    {
        if (this._disposed)
        {
            return;
        }

        this._client.ConfigurationChanged -= this.OnConfigurationChanged;
        this._client.Dispose();
        this._disposed = true;

        // ReSharper disable once GCSuppressFinalizeForTypeWithoutDestructor
        GC.SuppressFinalize(this);
    }

    private void OnConfigurationChanged() =>
        this.EventChannel.Writer.TryWrite(new ProviderEventPayload
        {
            Type = ProviderEventTypes.ProviderConfigurationChanged,
            ProviderName = Name
        });

    /// <inheritdoc/>
    public override Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(
        string flagKey, bool defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) =>
        this.ResolveFlag(flagKey, defaultValue, context, cancellationToken);

    /// <inheritdoc/>
    public override Task<ResolutionDetails<string>> ResolveStringValueAsync(
        string flagKey, string defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) =>
        this.ResolveFlag(flagKey, defaultValue, context, cancellationToken);

    /// <inheritdoc/>
    public override Task<ResolutionDetails<int>> ResolveIntegerValueAsync(
        string flagKey, int defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) =>
        this.ResolveFlag(flagKey, defaultValue, context, cancellationToken);

    /// <inheritdoc/>
    public override Task<ResolutionDetails<double>> ResolveDoubleValueAsync(
        string flagKey, double defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) =>
        this.ResolveFlag(flagKey, defaultValue, context, cancellationToken);

    /// <inheritdoc/>
    public override async Task<ResolutionDetails<Value>>
        ResolveStructureValueAsync(string flagKey, Value defaultValue,
            EvaluationContext? context = null,
            CancellationToken cancellationToken = default)

    {
        if (flagKey == null)
        {
            throw new ArgumentNullException(nameof(flagKey));
        }

        // We request JsonElement? with null default to get the raw JSON from the server.
        // This avoids type mismatch issues when deserializing object values as System.Text.Json
        // returns JsonElement for object types, which is not a valid Value constructor parameter.
        var response =
            await this._client.EvaluateFlag<JsonElement?>(flagKey, null, context, cancellationToken).ConfigureAwait(false);

        var resolvedValue = response.Value.HasValue
            ? response.Value.Value.ToValue()
            : defaultValue;

        return new ResolutionDetails<Value>(
            flagKey,
            resolvedValue,
            MapErrorType(response.ErrorCode ?? string.Empty),
            reason: response.Reason,
            variant: response.Variant,
            errorMessage: response.ErrorMessage,
            flagMetadata: response.Metadata != null ? new ImmutableMetadata(response.Metadata.ToPrimitiveTypes()) : null);
    }

    /// <summary>
    /// Resolves a flag of the specified type using the OFREP client.
    /// </summary>
    /// <typeparam name="T">The type of the flag value</typeparam>
    /// <param name="flagKey">The unique identifier for the flag</param>
    /// <param name="defaultValue">The default value to return if the flag cannot be resolved</param>
    /// <param name="context">Optional evaluation context with targeting information</param>
    /// <param name="cancellationToken">A token to cancel the operation</param>
    /// <returns>Resolution details containing the flag value and
    /// metadata</returns>
    private async Task<ResolutionDetails<T>> ResolveFlag<T>(
        string flagKey,
        T defaultValue,
        EvaluationContext? context,
        CancellationToken cancellationToken)
    {
        if (flagKey == null)
        {
            throw new ArgumentNullException(nameof(flagKey));
        }

        var response = await this._client.EvaluateFlag(flagKey, defaultValue, context, cancellationToken).ConfigureAwait(false);

        return new ResolutionDetails<T>(
            flagKey,
            response.Value != null ? response.Value : defaultValue,
            MapErrorType(response.ErrorCode ?? string.Empty),
            reason: response.Reason,
            variant: response.Variant,
            errorMessage: response.ErrorMessage,
            flagMetadata: response.Metadata != null ? new ImmutableMetadata(response.Metadata.ToPrimitiveTypes()) : null);
    }

    /// <summary>
    /// Maps OFREP error codes to OpenFeature ErrorType enum values.
    /// </summary>
    /// <param name="errorCode">The error code string from the OFREP
    /// response</param> <returns>The corresponding OpenFeature
    /// ErrorType</returns>
    private static ErrorType MapErrorType(string errorCode)
    {
        var code = errorCode.ToLowerInvariant();

        ErrorType result = code switch
        {
            ErrorCodes.FlagNotFound => ErrorType.FlagNotFound,
            ErrorCodes.TypeMismatch => ErrorType.TypeMismatch,
            ErrorCodes.ParseError => ErrorType.ParseError,
            ErrorCodes.ProviderNotReady => ErrorType.ProviderNotReady,
            ErrorCodes.InvalidContext => ErrorType.InvalidContext,
            ErrorCodes.TargetingKeyMissing => ErrorType.TargetingKeyMissing,
            ErrorCodes.ProviderFatal => ErrorType.ProviderFatal,
            ErrorCodes.GeneralError or ErrorCodes.General => ErrorType.General,
            _ => ErrorType.None
        };

        return result;
    }
}

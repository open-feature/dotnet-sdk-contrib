using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OpenFeature.Error;
using OpenFeature.Model;

namespace OpenFeature.Providers.Flagd.Api;

/// <summary>
/// A flagd flag evaluator: holds a flagd flag configuration and resolves flags against it. It combines flag storage
/// and flag evaluation in one abstraction, so that the flagd provider's in-process and file resolvers can use any
/// implementation, for example a WebAssembly evaluator, instead of the default <c>FlagdCore</c> from
/// <c>OpenFeature.Providers.Flagd.Core</c>.
/// </summary>
/// <remarks>
/// <para>
/// This is the .NET counterpart of the Java <c>dev.openfeature.contrib.tools.flagd.api.Evaluator</c> interface and of
/// the Go <c>github.com/open-feature/flagd/api</c> <c>Evaluator</c> interface. Like the Java interface, it uses the
/// OpenFeature SDK types (<see cref="ResolutionDetails{T}"/>, <see cref="EvaluationContext"/>, <see cref="Value"/>).
/// </para>
/// <para>
/// An evaluator performs no I/O. Fetching, syncing and watching flag configurations is the responsibility of the
/// provider, which hands each configuration to <see cref="SetConfigurations"/>.
/// </para>
/// <para>
/// <b>Resolution results.</b> The <c>Resolve*</c> methods apply the provider's conventions themselves, so the
/// provider returns their result unchanged:
/// </para>
/// <list type="bullet">
/// <item><description>a disabled flag resolves to the caller's default value with reason
/// <see cref="Constant.Reason.Disabled"/>;</description></item>
/// <item><description>"no value": a flag whose targeting selects no variant (no targeting, or a rule that returns
/// <c>null</c>) and that has no default variant resolves to the caller's default value with no variant and reason
/// <see cref="Constant.Reason.Default"/>, or the reason a <c>resolve</c> rule gives. The evaluator receives the
/// default value and returns that result itself, as in the Java flagd-api, so the provider passes it through
/// unchanged. A rule that returns <c>null</c> for a flag that does have a default variant resolves to that variant,
/// with the same reason;</description></item>
/// <item><description>the flag metadata, when returned, contains the flag set metadata, overridden by the flag's
/// own metadata, overridden by the metadata of a <c>resolve</c> rule (which cannot override <c>flagSetId</c> or
/// <c>version</c>).</description></item>
/// </list>
/// <para>
/// <b>Errors.</b> Evaluation errors are thrown as <see cref="FeatureProviderException"/> (or one of its subtypes)
/// carrying the <see cref="Constant.ErrorType"/>, for example <see cref="Constant.ErrorType.FlagNotFound"/>,
/// <see cref="Constant.ErrorType.TypeMismatch"/>, <see cref="Constant.ErrorType.ParseError"/> or
/// <see cref="Constant.ErrorType.General"/>. The OpenFeature SDK turns them into the caller's default value with
/// reason <see cref="Constant.Reason.Error"/>.
/// </para>
/// <para>
/// <b>Concurrency.</b> Implementations must be safe for concurrent use: flags are resolved while new configurations
/// are set. Each resolution should see either the previous or the new configuration in full.
/// </para>
/// <para>
/// Experimental: this interface may change in future versions.
/// </para>
/// </remarks>
public interface IFlagdEvaluator
{
    /// <summary>
    /// Prepares the evaluator, for example by loading the flag JSON schemas or a WebAssembly module. The provider
    /// calls it once, before the first <see cref="SetConfigurations"/>. Implementations with nothing to prepare
    /// return a completed task.
    /// </summary>
    /// <param name="cancellationToken">A token to cancel the initialization.</param>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the loaded flags and flag set metadata with the given flagd flag configuration.
    /// </summary>
    /// <param name="json">A flagd flag configuration in JSON.</param>
    /// <returns>
    /// The keys of the flags that were added, removed or whose definition changed. The provider emits
    /// <c>PROVIDER_CONFIGURATION_CHANGED</c> with these keys.
    /// </returns>
    /// <exception cref="System.ArgumentNullException">If <paramref name="json"/> is <c>null</c>.</exception>
    /// <exception cref="ParseErrorException">
    /// If the configuration cannot be parsed. The previously loaded flags and metadata must be left untouched.
    /// </exception>
    IReadOnlyList<string> SetConfigurations(string json);

    /// <summary>
    /// Gets the keys of all currently loaded flags.
    /// </summary>
    /// <returns>A snapshot of the flag keys; empty when no configuration has been loaded.</returns>
    IReadOnlyList<string> GetFlagKeys();

    /// <summary>
    /// Gets the flag set metadata: the top-level <c>metadata</c> of the loaded configuration.
    /// </summary>
    /// <returns>The metadata; empty when none was provided.</returns>
    IReadOnlyDictionary<string, object> GetFlagSetMetadata();

    /// <summary>Resolves a boolean flag.</summary>
    /// <param name="flagKey">The flag key.</param>
    /// <param name="defaultValue">The value returned when the flag is disabled or has no default variant.</param>
    /// <param name="context">The evaluation context, if any.</param>
    /// <returns>The resolution.</returns>
    /// <exception cref="FeatureProviderException">If the flag cannot be evaluated.</exception>
    ResolutionDetails<bool> ResolveBoolean(string flagKey, bool defaultValue, EvaluationContext context = null);

    /// <summary>Resolves a string flag.</summary>
    /// <param name="flagKey">The flag key.</param>
    /// <param name="defaultValue">The value returned when the flag is disabled or has no default variant.</param>
    /// <param name="context">The evaluation context, if any.</param>
    /// <returns>The resolution.</returns>
    /// <exception cref="FeatureProviderException">If the flag cannot be evaluated.</exception>
    ResolutionDetails<string> ResolveString(string flagKey, string defaultValue, EvaluationContext context = null);

    /// <summary>Resolves an integer flag.</summary>
    /// <param name="flagKey">The flag key.</param>
    /// <param name="defaultValue">The value returned when the flag is disabled or has no default variant.</param>
    /// <param name="context">The evaluation context, if any.</param>
    /// <returns>The resolution.</returns>
    /// <exception cref="FeatureProviderException">If the flag cannot be evaluated.</exception>
    ResolutionDetails<int> ResolveInteger(string flagKey, int defaultValue, EvaluationContext context = null);

    /// <summary>Resolves a double flag.</summary>
    /// <param name="flagKey">The flag key.</param>
    /// <param name="defaultValue">The value returned when the flag is disabled or has no default variant.</param>
    /// <param name="context">The evaluation context, if any.</param>
    /// <returns>The resolution.</returns>
    /// <exception cref="FeatureProviderException">If the flag cannot be evaluated.</exception>
    ResolutionDetails<double> ResolveDouble(string flagKey, double defaultValue, EvaluationContext context = null);

    /// <summary>Resolves a structure (object) flag.</summary>
    /// <param name="flagKey">The flag key.</param>
    /// <param name="defaultValue">The value returned when the flag is disabled or has no default variant.</param>
    /// <param name="context">The evaluation context, if any.</param>
    /// <returns>The resolution.</returns>
    /// <exception cref="FeatureProviderException">If the flag cannot be evaluated.</exception>
    ResolutionDetails<Value> ResolveStructure(string flagKey, Value defaultValue, EvaluationContext context = null);
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using OpenFeature.Constant;
using OpenFeature.Error;
using OpenFeature.Model;

namespace OpenFeature.Providers.Flagd.Api.Testkit;

/// <summary>
/// Runs the steps of one scenario against one evaluator. The step definitions match those of the Java
/// <c>flagd-api-testkit</c> and the Go <c>api-testkit</c>.
/// </summary>
internal sealed class ScenarioRunner
{
    private readonly TestkitScenario _scenario;
    private readonly Func<string, IFlagdEvaluator> _evaluatorFactory;
    private readonly List<KeyValuePair<Regex, Action<Match, TestkitStep>>> _stepDefinitions;
    private readonly Dictionary<string, Value> _context = new Dictionary<string, Value>();

    private IFlagdEvaluator _evaluator;
    private string _targetingKey;
    private string _flagType;
    private string _flagKey;
    private object _defaultValue;
    private EvaluationResult _result;

    internal ScenarioRunner(TestkitScenario scenario, Func<string, IFlagdEvaluator> evaluatorFactory)
    {
        _scenario = scenario;
        _evaluatorFactory = evaluatorFactory;
        _stepDefinitions = new List<KeyValuePair<Regex, Action<Match, TestkitStep>>>
        {
            Step(@"^an evaluator$", (_, _) => AnEvaluator()),
            Step(@"^a ([A-Za-z]+)-flag with key ""([^""]*)"" and a fallback value ""(.*)""$",
                (m, _) => AFlag(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)),
            Step(@"^the flag was evaluated with details$", (_, _) => Evaluate()),
            Step(@"^the resolved details value should be ""(.*)""$", (m, _) => ValueShouldBe(m.Groups[1].Value)),
            Step(@"^the reason should be ""([^""]*)""$", (m, _) => ReasonShouldBe(m.Groups[1].Value)),
            Step(@"^the variant should be ""([^""]*)""$", (m, _) => VariantShouldBe(m.Groups[1].Value)),
            Step(@"^the error-code should be ""([^""]*)""$", (m, _) => ErrorCodeShouldBe(m.Groups[1].Value)),
            Step(@"^the resolved metadata is empty$", (_, _) => MetadataIsEmpty()),
            Step(@"^the resolved metadata should contain$", (_, s) => MetadataShouldContain(s)),
            Step(@"^a context containing a key ""([^""]*)"", with type ""([^""]*)"" and with value ""(.*)""$",
                (m, _) => ContextKey(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)),
            Step(@"^a context with the following keys:$", (_, s) => ContextKeys(s)),
            Step(@"^a context containing a targeting key with value ""([^""]*)""$",
                (m, _) => _targetingKey = m.Groups[1].Value),
            Step(@"^a context containing a nested property with outer key ""([^""]*)"" and inner key ""([^""]*)"", with value ""([^""]*)""$",
                (m, _) => ContextNestedProperty(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value)),
        };
    }

    internal void Run()
    {
        foreach (var step in _scenario.Steps)
        {
            var definition = _stepDefinitions
                .Select(d => new { Match = d.Key.Match(step.Text), Action = d.Value })
                .FirstOrDefault(d => d.Match.Success);
            if (definition == null)
            {
                throw new TestkitAssertionException($"{_scenario.Id}: undefined step \"{step.Text}\".");
            }

            try
            {
                definition.Action(definition.Match, step);
            }
            catch (Exception ex)
            {
                throw new TestkitAssertionException($"{_scenario.Id}: step \"{step.Text}\" failed: {ex.Message}", ex);
            }
        }
    }

    private static KeyValuePair<Regex, Action<Match, TestkitStep>> Step(string pattern, Action<Match, TestkitStep> action) =>
        new KeyValuePair<Regex, Action<Match, TestkitStep>>(new Regex(pattern, RegexOptions.CultureInvariant), action);

    private void AnEvaluator()
    {
        _evaluator = _evaluatorFactory(_scenario.Flags)
                     ?? throw new TestkitAssertionException("the evaluator factory returned null.");
    }

    private void AFlag(string flagType, string key, string defaultValue)
    {
        _flagType = flagType;
        _flagKey = key;
        _defaultValue = TestkitValues.FlagValue(defaultValue, flagType);
    }

    private void Evaluate()
    {
        if (_evaluator == null)
        {
            throw new TestkitAssertionException("no evaluator: missing step \"an evaluator\".");
        }

        var builder = EvaluationContext.Builder();
        foreach (var entry in _context)
        {
            builder.Set(entry.Key, entry.Value);
        }

        if (_targetingKey != null)
        {
            builder.SetTargetingKey(_targetingKey);
        }

        var context = builder.Build();
        switch (_flagType)
        {
            case "Boolean":
                Evaluate(() => _evaluator.ResolveBoolean(_flagKey, (bool)_defaultValue, context));
                break;
            case "String":
                Evaluate(() => _evaluator.ResolveString(_flagKey, (string)_defaultValue, context));
                break;
            case "Integer":
                Evaluate(() => _evaluator.ResolveInteger(_flagKey, (int)_defaultValue, context));
                break;
            case "Float":
                Evaluate(() => _evaluator.ResolveDouble(_flagKey, (double)_defaultValue, context));
                break;
            case "Object":
                Evaluate(() => _evaluator.ResolveStructure(_flagKey, (Value)_defaultValue, context));
                break;
            default:
                throw new TestkitAssertionException($"unknown flag type \"{_flagType}\".");
        }
    }

    // Mirrors the OpenFeature SDK: an error, thrown or returned, resolves to the caller's default value.
    private void Evaluate<T>(Func<ResolutionDetails<T>> resolve)
    {
        try
        {
            var details = resolve();
            _result = details.ErrorType != ErrorType.None
                ? EvaluationResult.Error(_defaultValue, Describe(details.ErrorType), details.ErrorMessage, details.FlagMetadata)
                : new EvaluationResult(details.Value, details.Variant, details.Reason, null, null, details.FlagMetadata);
        }
        catch (FeatureProviderException ex)
        {
            _result = EvaluationResult.Error(_defaultValue, Describe(ex.ErrorType), ex.Message, null);
        }
        catch (Exception ex)
        {
            _result = EvaluationResult.Error(_defaultValue, Describe(ErrorType.General), ex.Message, null);
        }
    }

    private EvaluationResult Result => _result
                                       ?? throw new TestkitAssertionException(
                                           "the flag was not evaluated: missing step \"the flag was evaluated with details\".");

    private void ValueShouldBe(string expected)
    {
        var result = Result;
        var want = TestkitValues.FlagValue(expected, _flagType);
        if (!TestkitValues.AreEqual(want, result.Value))
        {
            throw new TestkitAssertionException(
                $"expected value {TestkitValues.Format(want)}, got {TestkitValues.Format(result.Value)} " +
                $"(reason {result.Reason}, error {result.ErrorCode} {result.ErrorMessage}).");
        }
    }

    private void ReasonShouldBe(string expected)
    {
        var result = Result;
        if (result.Reason != expected)
        {
            throw new TestkitAssertionException(
                $"expected reason {expected}, got {result.Reason} (error {result.ErrorCode} {result.ErrorMessage}).");
        }
    }

    private void VariantShouldBe(string expected)
    {
        var result = Result;
        if (result.Variant != expected)
        {
            throw new TestkitAssertionException($"expected variant \"{expected}\", got \"{result.Variant}\".");
        }
    }

    private void ErrorCodeShouldBe(string expected)
    {
        var result = Result;
        var actual = result.ErrorCode ?? string.Empty;
        if (actual != expected)
        {
            throw new TestkitAssertionException(
                $"expected error code \"{expected}\", got \"{actual}\" ({result.ErrorMessage}).");
        }
    }

    private void MetadataIsEmpty()
    {
        var metadata = Result.Metadata;
        var count = metadata == null ? 0 : TestkitValues.Count(metadata);
        if (count != 0)
        {
            throw new TestkitAssertionException($"expected no metadata, got {count} entries.");
        }
    }

    private void MetadataShouldContain(TestkitStep step)
    {
        var metadata = Result.Metadata ?? throw new TestkitAssertionException("expected metadata, got none.");
        foreach (var row in Rows(step))
        {
            var key = row["key"];
            var type = row["metadata_type"];
            var value = row["value"];
            object actual;
            object expected;
            switch (type)
            {
                case "String":
                    expected = value;
                    actual = metadata.GetString(key);
                    break;
                case "Integer":
                    expected = int.Parse(value, CultureInfo.InvariantCulture);
                    actual = metadata.GetInt(key);
                    break;
                case "Float":
                    expected = double.Parse(value, CultureInfo.InvariantCulture);
                    actual = metadata.GetDouble(key);
                    break;
                case "Boolean":
                    expected = bool.Parse(value);
                    actual = metadata.GetBool(key);
                    break;
                default:
                    throw new TestkitAssertionException($"unknown metadata type \"{type}\".");
            }

            if (!Equals(expected, actual))
            {
                throw new TestkitAssertionException(
                    $"expected metadata \"{key}\" to be {TestkitValues.Format(expected)}, got {TestkitValues.Format(actual)}.");
            }
        }
    }

    private void ContextKey(string key, string type, string value)
    {
        _context[key] = TestkitValues.ContextValue(value, type);
    }

    private void ContextKeys(TestkitStep step)
    {
        foreach (var row in Rows(step))
        {
            ContextKey(row["key"], row["type"], row["value"]);
        }
    }

    private void ContextNestedProperty(string outer, string inner, string value)
    {
        _context[outer] = new Value(new Structure(new Dictionary<string, Value> { { inner, new Value(value) } }));
    }

    private static IEnumerable<Dictionary<string, string>> Rows(TestkitStep step)
    {
        if (step.Table == null || step.Table.Count == 0)
        {
            throw new TestkitAssertionException("expected a data table with a header row.");
        }

        var header = step.Table[0];
        return step.Table.Skip(1).Select(row =>
            header.Select((column, i) => new { column, value = row[i] }).ToDictionary(c => c.column, c => c.value));
    }

    private static string Describe(ErrorType errorType)
    {
        var field = typeof(ErrorType).GetField(errorType.ToString());
        return field?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? errorType.ToString();
    }

    private sealed class EvaluationResult
    {
        internal EvaluationResult(object value, string variant, string reason, string errorCode, string errorMessage,
            ImmutableMetadata metadata)
        {
            Value = value;
            Variant = variant;
            Reason = reason;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            Metadata = metadata;
        }

        internal object Value { get; }
        internal string Variant { get; }
        internal string Reason { get; }
        internal string ErrorCode { get; }
        internal string ErrorMessage { get; }
        internal ImmutableMetadata Metadata { get; }

        internal static EvaluationResult Error(object defaultValue, string errorCode, string errorMessage,
            ImmutableMetadata metadata) =>
            new EvaluationResult(defaultValue, null, Constant.Reason.Error, errorCode, errorMessage, metadata);
    }
}

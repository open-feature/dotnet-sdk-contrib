using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using OpenFeature.Model;

namespace OpenFeature.Providers.Flagd.Api.Testkit;

/// <summary>
/// Converts the values written in the features to the types of <see cref="IFlagdEvaluator"/>, and compares them.
/// </summary>
internal static class TestkitValues
{
    private static readonly PropertyInfo MetadataCount = typeof(ImmutableMetadata)
        .GetProperty("Count", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    /// <summary>A flag value (default or expected) of the given flag type.</summary>
    internal static object FlagValue(string value, string flagType)
    {
        switch (flagType)
        {
            case "Boolean":
                return bool.Parse(value);
            case "String":
                return value;
            case "Integer":
                return value.Length == 0 ? 0 : int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            case "Float":
                return value.Length == 0 ? 0d : double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            case "Object":
                return ObjectValue(value);
            default:
                throw new TestkitAssertionException($"unknown flag type \"{flagType}\".");
        }
    }

    /// <summary>An evaluation context value of the given type.</summary>
    internal static Value ContextValue(string value, string type)
    {
        switch (type)
        {
            case "String":
                return new Value(value);
            case "Boolean":
                return new Value(bool.Parse(value));
            case "Integer":
                var integer = long.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture);
                return integer >= int.MinValue && integer <= int.MaxValue ? new Value((int)integer) : new Value((double)integer);
            case "Float":
                return new Value(double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));
            case "Object":
                return ObjectValue(value);
            case "Null":
                return new Value();
            default:
                throw new TestkitAssertionException($"unknown context value type \"{type}\".");
        }
    }

    internal static bool AreEqual(object expected, object actual)
    {
        if (expected is Value expectedValue)
        {
            return actual is Value actualValue && ValuesEqual(expectedValue, actualValue);
        }

        return Equals(expected, actual);
    }

    internal static int Count(ImmutableMetadata metadata) =>
        MetadataCount?.GetValue(metadata) as int?
        ?? throw new TestkitAssertionException("cannot count the entries of ImmutableMetadata.");

    internal static string Format(object value)
    {
        switch (value)
        {
            case null:
                return "null";
            case string s:
                return "\"" + s + "\"";
            case Value v:
                return Format(v);
            case IFormattable f:
                return f.ToString(null, CultureInfo.InvariantCulture);
            default:
                return value.ToString();
        }
    }

    private static string Format(Value value)
    {
        if (value == null || value.IsNull)
        {
            return "null";
        }

        if (value.IsStructure)
        {
            return "{" + string.Join(", ", value.AsStructure.Select(e => "\"" + e.Key + "\": " + Format(e.Value))) + "}";
        }

        if (value.IsList)
        {
            return "[" + string.Join(", ", value.AsList.Select(Format)) + "]";
        }

        return Format(value.AsObject);
    }

    private static Value ObjectValue(string json)
    {
        if (json.Length == 0)
        {
            return new Value(new Structure(new Dictionary<string, Value>()));
        }

        // Gherkin table cells keep the escaped quotes of JSON values: {\"a\": 1}
        json = json.Replace("\\\"", "\"");
        using var document = JsonDocument.Parse(json);
        return FromJson(document.RootElement);
    }

    private static Value FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                return new Value(new Structure(element.EnumerateObject()
                    .ToDictionary(p => p.Name, p => FromJson(p.Value))));
            case JsonValueKind.Array:
                return new Value(element.EnumerateArray().Select(FromJson).ToList());
            case JsonValueKind.String:
                return new Value(element.GetString());
            case JsonValueKind.Number:
                return new Value(element.GetDouble());
            case JsonValueKind.True:
                return new Value(true);
            case JsonValueKind.False:
                return new Value(false);
            default:
                return new Value();
        }
    }

    // Structural equality; numbers are equal when their values are, whatever their CLR type.
    private static bool ValuesEqual(Value expected, Value actual)
    {
        if (expected == null || expected.IsNull)
        {
            return actual == null || actual.IsNull;
        }

        if (actual == null)
        {
            return false;
        }

        if (expected.IsNumber)
        {
            return actual.IsNumber && expected.AsDouble == actual.AsDouble;
        }

        if (expected.IsStructure)
        {
            if (!actual.IsStructure || expected.AsStructure.Count != actual.AsStructure.Count)
            {
                return false;
            }

            return expected.AsStructure.All(e =>
                actual.AsStructure.TryGetValue(e.Key, out var other) && ValuesEqual(e.Value, other));
        }

        if (expected.IsList)
        {
            return actual.IsList
                   && expected.AsList.Count == actual.AsList.Count
                   && expected.AsList.Zip(actual.AsList, ValuesEqual).All(equal => equal);
        }

        return Equals(expected.AsObject, actual.AsObject);
    }
}

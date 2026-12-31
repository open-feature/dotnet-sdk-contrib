using System;
using System.Globalization;
using OpenFeature.Model;

namespace OpenFeature.Tck;

/// <summary>Turns the text of a scenario into the values of the SDK, and compares and prints them.</summary>
internal static class FlagValues
{
    internal static object Parse(string type, string text) => type switch
    {
        "Boolean" => bool.Parse(text),
        "String" => text,
        "Integer" => int.Parse(text, CultureInfo.InvariantCulture),
        "Float" => double.Parse(text, CultureInfo.InvariantCulture),
        // The canonical scenarios name no other structure.
        "Object" when text == "{}" => new Value(Structure.Empty),
        _ => throw new FormatException($"cannot read \"{text}\" as {type}"),
    };

    /// <summary>
    /// Compares a member of a structure. The SDK keeps every number in a structure as a double, so an integer is
    /// compared by its value.
    /// </summary>
    internal static bool MemberEquals(object expected, Value? actual) =>
        Equals(expected is int number ? (double)number : expected, actual?.AsObject);

    /// <summary>The value with its type, so that a message never reads "expected 10, got 10".</summary>
    internal static string Format(object? value) => value switch
    {
        null => "null",
        Value wrapped => Format(wrapped.AsObject),
        Structure structure => $"a structure with {structure.Count} members",
        _ => $"\"{Convert.ToString(value, CultureInfo.InvariantCulture)}\" ({value.GetType().Name})",
    };
}

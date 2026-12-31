using System;
using System.ComponentModel;
using System.Reflection;

namespace OpenFeature.Tck;

internal static class EnumText
{
    /// <summary>The text of an enum member. The SDK and Cucumber Messages keep the one of their specification in a description.</summary>
    internal static string Of(Enum value) =>
        value.GetType().GetField(value.ToString())?.GetCustomAttribute<DescriptionAttribute>()?.Description ?? value.ToString();
}

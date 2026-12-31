using System;

namespace OpenFeature.Tck;

/// <summary>Thrown when a run did not pass. The message holds the complete result.</summary>
public sealed class ProviderTckException : Exception
{
    internal ProviderTckException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

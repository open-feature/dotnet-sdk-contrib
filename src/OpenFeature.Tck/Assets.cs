using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpenFeature.Tck;

/// <summary>
/// The files of the specification this suite runs: the scenarios, the flag set and the control API. They are owned by
/// open-feature/spec and embedded at build time, by their path in <c>specification/assets/provider-tck</c>.
/// </summary>
internal static class Assets
{
    internal const string FlagSet = "flags/canonical-flags.json";

    /// <summary>
    /// SHA-256 over all embedded files. Every run compares it, so a build with other files than the ones this suite
    /// was written for gives no result. When the submodule moves, the failure message shows the new value.
    /// </summary>
    internal const string ExpectedDigest = "47bd565367f60d1df83c211aa799d54c1955e17232423aee7f304004ea8df681";

    /// <summary>The commit of open-feature/spec the files come from. It changes together with the digest.</summary>
    internal const string Revision = "10b1a610ed0afe6bf0e38b441d7362f5a76cb47d";

    private static readonly string[] Folders = { "flags/", "gherkin/", "openapi/" };

    /// <summary>The embedded files by path, with <c>\n</c> line endings whatever git did to them on checkout.</summary>
    internal static IReadOnlyDictionary<string, string> Read()
    {
        var assembly = typeof(Assets).Assembly;
        var files = new Dictionary<string, string>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => Folders.Any(f => n.StartsWith(f, StringComparison.Ordinal))))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!, Encoding.UTF8);
            files[name] = reader.ReadToEnd().Replace("\r\n", "\n");
        }

        return files;
    }

    /// <summary>
    /// The digest of the files: path, length and content of each, in the order of the paths. The Go suite computes the
    /// same value.
    /// </summary>
    internal static string Digest(IReadOnlyDictionary<string, string> files)
    {
        using var content = new MemoryStream();
        foreach (var file in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var body = Encoding.UTF8.GetBytes(file.Value);
            var header = Encoding.UTF8.GetBytes($"{file.Key}\n{body.Length}\n");
            content.Write(header, 0, header.Length);
            content.Write(body, 0, body.Length);
        }

        return Sha256(content.ToArray());
    }

    internal static string Sha256(byte[] content)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(content).Select(b => b.ToString("x2")));
    }
}

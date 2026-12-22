using System;
using System.IO;

namespace AiSniProxy.Core;

public static class EmbeddedFallback
{
    private const string ResourceName = "AiSniProxy.Core.Resources.fallback.txt";

    public static bool HasList
    {
        get
        {
            try
            {
                using var stream = typeof(EmbeddedFallback).Assembly.GetManifestResourceStream(ResourceName);
                return stream is not null && stream.Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static string[] ReadLines()
    {
        var assembly = typeof(EmbeddedFallback).Assembly;
        using var stream = assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n');
    }
}

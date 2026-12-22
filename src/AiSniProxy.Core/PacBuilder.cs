using System.Collections.Generic;
using System.Text;

namespace AiSniProxy.Core;

public static class PacBuilder
{
    public static string Build(DomainList list, string proxyHost, int proxyPort)
    {
        var builder = new StringBuilder(list.Count * 32 + 512);
        builder.Append("function FindProxyForURL(url, host) {\n");
        builder.Append("    host = host.toLowerCase();\n");
        builder.Append("    if (host.charAt(host.length - 1) == '.') host = host.slice(0, -1);\n");
        builder.Append("    var labels = host.split('.');\n");
        builder.Append("    for (var i = 0; i < labels.length; i++) {\n");
        builder.Append("        var suffix = labels.slice(i).join('.');\n");

        builder.Append("        if (exact[suffix]) return \"PROXY ").Append(proxyHost).Append(':').Append(proxyPort).Append("\";\n");
        builder.Append("        if (wild[suffix]) return \"PROXY ").Append(proxyHost).Append(':').Append(proxyPort).Append("\";\n");
        builder.Append("    }\n");
        builder.Append("    return \"DIRECT\";\n");
        builder.Append("}\n");
        builder.Append("var exact = {");
        AppendEntries(builder, list.ExactEntries);
        builder.Append("};\n");
        builder.Append("var wild = {");
        AppendEntries(builder, list.Wildcards);
        builder.Append("};\n");
        return builder.ToString();
    }

    private static void AppendEntries(StringBuilder builder, IEnumerable<string> entries)
    {
        var first = true;
        foreach (var entry in entries)
        {
            if (!first)
            {
                builder.Append(',');
            }

            builder.Append('"').Append(entry).Append("\":1");
            first = false;
        }
    }
}

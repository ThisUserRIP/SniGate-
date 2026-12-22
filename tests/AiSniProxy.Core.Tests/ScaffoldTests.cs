using AiSniProxy.Core;
using Xunit;

namespace AiSniProxy.Core.Tests;

public class ScaffoldTests
{
    [Fact]
    public void ProjectReferencesResolve()
    {
        Assert.NotNull(typeof(ScaffoldTests));
    }
}

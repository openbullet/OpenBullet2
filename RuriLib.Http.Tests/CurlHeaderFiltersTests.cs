using RuriLib.Http.Curl.Internal;
using Xunit;

namespace RuriLib.Http.Tests;

public class CurlHeaderFiltersTests
{
    [Theory]
    [InlineData("Referer")]
    [InlineData("referer")]
    [InlineData("Origin")]
    [InlineData("X-Custom")]
    public void ShouldSkipRequestHeader_WithBrowserHeaders_KeepsContextHeaders(string name)
    {
        // Referer/Origin are request-context headers that curl_easy_impersonate
        // does not seed, so a user-supplied value must be sent (issue #1237).
        Assert.False(CurlHeaderFilters.ShouldSkipRequestHeader(name, useBrowserHeaders: true));
    }

    [Theory]
    [InlineData("User-Agent")]
    [InlineData("user-agent")]
    [InlineData("Accept")]
    [InlineData("Sec-Ch-Ua")]
    public void ShouldSkipRequestHeader_WithBrowserHeaders_SkipsFingerprintHeaders(string name)
    {
        Assert.True(CurlHeaderFilters.ShouldSkipRequestHeader(name, useBrowserHeaders: true));
    }

    [Theory]
    [InlineData("User-Agent")]
    [InlineData("Accept")]
    [InlineData("Referer")]
    public void ShouldSkipRequestHeader_WithoutBrowserHeaders_KeepsFingerprintHeaders(string name)
    {
        Assert.False(CurlHeaderFilters.ShouldSkipRequestHeader(name, useBrowserHeaders: false));
    }

    [Theory]
    [InlineData("Content-Length")]
    [InlineData("Transfer-Encoding")]
    public void ShouldSkipRequestHeader_AlwaysSkipsManagedHeaders(string name)
    {
        Assert.True(CurlHeaderFilters.ShouldSkipRequestHeader(name, useBrowserHeaders: false));
        Assert.True(CurlHeaderFilters.ShouldSkipRequestHeader(name, useBrowserHeaders: true));
    }
}

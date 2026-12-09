using System;
using System.Collections.Generic;

namespace RuriLib.Http.Curl.Internal;

internal static class CurlHeaderFilters
{
    // Headers whose values are part of the browser fingerprint seeded by
    // curl_easy_impersonate. When browser headers are enabled we skip the
    // user-supplied copies so the fingerprint stays intact.
    // Note: "Origin" and "Referer" are deliberately NOT listed here. They are
    // request-context headers that curl_easy_impersonate does not seed, so
    // skipping them simply dropped user-supplied values (see issue #1237).
    private static readonly HashSet<string> BrowserManagedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept",
        "Accept-Encoding",
        "Accept-Language",
        "Connection",
        "Host",
        "Priority",
        "Sec-Ch-Ua",
        "Sec-Ch-Ua-Arch",
        "Sec-Ch-Ua-Bitness",
        "Sec-Ch-Ua-Full-Version",
        "Sec-Ch-Ua-Full-Version-List",
        "Sec-Ch-Ua-Mobile",
        "Sec-Ch-Ua-Model",
        "Sec-Ch-Ua-Platform",
        "Sec-Ch-Ua-Platform-Version",
        "Sec-Fetch-Dest",
        "Sec-Fetch-Mode",
        "Sec-Fetch-Site",
        "Sec-Fetch-User",
        "Upgrade-Insecure-Requests",
        "User-Agent"
    };

    private static readonly HashSet<string> AlwaysManagedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Length",
        "Transfer-Encoding"
    };

    public static bool ShouldSkipRequestHeader(string name, bool useBrowserHeaders)
        => AlwaysManagedHeaders.Contains(name)
        || (useBrowserHeaders && BrowserManagedHeaders.Contains(name));
}

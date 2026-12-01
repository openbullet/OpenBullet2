using RuriLib.Http.Curl.Native;
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RuriLib.Http.Curl.Internal;

internal sealed class CurlEasyTransfer : IDisposable
{
    private const long CurlSslVersionTlsV12 = 6;
    private const long CurlSslVersionMaxDefault = 1 << 16;
    private static readonly HashSet<int> DefaultEnabledTlsExtensions =
    [
        0,
        10,
        11,
        13,
        16,
        23,
        35,
        43,
        45,
        51,
        65281
    ];

    private static readonly Dictionary<int, string> TlsCipherNames = new()
    {
        [0x000A] = "TLS_RSA_WITH_3DES_EDE_CBC_SHA",
        [0x002F] = "TLS_RSA_WITH_AES_128_CBC_SHA",
        [0x0035] = "TLS_RSA_WITH_AES_256_CBC_SHA",
        [0x009C] = "TLS_RSA_WITH_AES_128_GCM_SHA256",
        [0x009D] = "TLS_RSA_WITH_AES_256_GCM_SHA384",
        [0x1301] = "TLS_AES_128_GCM_SHA256",
        [0x1302] = "TLS_AES_256_GCM_SHA384",
        [0x1303] = "TLS_CHACHA20_POLY1305_SHA256",
        [0xC008] = "TLS_ECDHE_ECDSA_WITH_3DES_EDE_CBC_SHA",
        [0xC009] = "TLS_ECDHE_ECDSA_WITH_AES_128_CBC_SHA",
        [0xC00A] = "TLS_ECDHE_ECDSA_WITH_AES_256_CBC_SHA",
        [0xC012] = "TLS_ECDHE_RSA_WITH_3DES_EDE_CBC_SHA",
        [0xC013] = "TLS_ECDHE_RSA_WITH_AES_128_CBC_SHA",
        [0xC014] = "TLS_ECDHE_RSA_WITH_AES_256_CBC_SHA",
        [0xC02B] = "TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256",
        [0xC02C] = "TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384",
        [0xC02F] = "TLS_ECDHE_RSA_WITH_AES_128_GCM_SHA256",
        [0xC030] = "TLS_ECDHE_RSA_WITH_AES_256_GCM_SHA384",
        [0xCCA8] = "TLS_ECDHE_RSA_WITH_CHACHA20_POLY1305_SHA256",
        [0xCCA9] = "TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256"
    };

    private static readonly Dictionary<int, string> TlsEcCurveNames = new()
    {
        [23] = "P-256",
        [24] = "P-384",
        [25] = "P-521",
        [29] = "X25519",
        [4588] = "X25519MLKEM768"
    };

    private readonly nint handle;
    private readonly CurlRequestContext context;
    private readonly GCHandle contextHandle;
    // Keep callback delegates rooted for the whole easy handle lifetime. libcurl
    // stores only raw function pointers, so these must not be collected mid-transfer.
    private readonly CurlWriteCallback writeCallback;
    private readonly CurlWriteCallback headerCallback;
    private readonly CurlProgressCallback progressCallback;
    private readonly CurlDebugCallback debugCallback;
    private readonly byte[] errorBuffer = new byte[256];
    private readonly GCHandle errorBufferHandle;
    // String options and curl_slist entries are borrowed by libcurl until cleanup.
    // Hold and free the unmanaged memory together with the easy handle.
    private readonly List<nint> nativeStrings = [];
    private GCHandle requestBodyHandle;
    private nint headerList;
    private bool disposed;

    public CurlEasyTransfer(CurlRequestContext context)
    {
        this.context = context ?? throw new ArgumentNullException(nameof(context));

        CurlGlobal.Initialize();
        handle = CurlNativeMethods.EasyInit();

        if (handle == 0)
        {
            throw new InvalidOperationException("curl_easy_init failed");
        }

        contextHandle = GCHandle.Alloc(context);
        errorBufferHandle = GCHandle.Alloc(errorBuffer, GCHandleType.Pinned);
        writeCallback = OnWrite;
        headerCallback = OnHeader;
        progressCallback = OnProgress;
        debugCallback = OnDebug;
    }

    public async Task ConfigureAsync(HttpRequestMessage request, CurlImpersonateHandlerOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(request.RequestUri);

        SetPointerOption(CurlOption.ErrorBuffer, errorBufferHandle.AddrOfPinnedObject());
        SetLongOption(CurlOption.NoSignal, 1);
        SetLongOption(CurlOption.NoProgress, 0);
        SetPointerOption(CurlOption.WriteFunction, Marshal.GetFunctionPointerForDelegate(writeCallback));
        SetPointerOption(CurlOption.WriteData, GCHandle.ToIntPtr(contextHandle));
        SetPointerOption(CurlOption.HeaderFunction, Marshal.GetFunctionPointerForDelegate(headerCallback));
        SetPointerOption(CurlOption.HeaderData, GCHandle.ToIntPtr(contextHandle));
        SetPointerOption(CurlOption.XferInfoFunction, Marshal.GetFunctionPointerForDelegate(progressCallback));
        SetPointerOption(CurlOption.XferInfoData, GCHandle.ToIntPtr(contextHandle));

        if (context.RequestHeadersCallback is not null)
        {
            SetLongOption(CurlOption.Verbose, 1);
            SetPointerOption(CurlOption.DebugFunction, Marshal.GetFunctionPointerForDelegate(debugCallback));
            SetPointerOption(CurlOption.DebugData, GCHandle.ToIntPtr(contextHandle));
        }

        SetHttpVersionIfNeeded(request);
        var browserHeadersSeeded = Impersonate(options);

        SetStringOption(CurlOption.Url, request.RequestUri.AbsoluteUri);
        SetTimeouts(options);
        SetProxy(options);
        SetCertificateValidation(options);
        ConfigureMethod(request);
        ConfigureHeaders(request, options, browserHeadersSeeded);

        if (request.Content is not null)
        {
            var body = await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            ConfigureRequestBody(body);
        }
    }

    public CurlResponseData Perform(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var multiTransfer = new CurlMultiTransfer(handle);
        var result = multiTransfer.Perform(cancellationToken);

        if (result == CurlCode.Ok)
        {
            return context.BuildResponse(GetHttpVersion());
        }

        if (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        throw new CurlImpersonateException(result, GetErrorMessage());
    }

    private Version? GetHttpVersion()
    {
        var result = CurlNativeMethods.EasyGetInfo(handle, CurlInfo.HttpVersion, out var value);

        if (result != CurlCode.Ok)
        {
            return null;
        }

        return (CurlHttpVersion)value switch
        {
            CurlHttpVersion.Version10 => new Version(1, 0),
            CurlHttpVersion.Version11 => new Version(1, 1),
            CurlHttpVersion.Version20 => new Version(2, 0),
            CurlHttpVersion.Version2Tls => new Version(2, 0),
            CurlHttpVersion.Version2PriorKnowledge => new Version(2, 0),
            CurlHttpVersion.Version30 => new Version(3, 0),
            CurlHttpVersion.Version3Only => new Version(3, 0),
            _ => null
        };
    }

    private void SetHttpVersionIfNeeded(HttpRequestMessage request)
    {
        if (request.Version <= new Version(1, 1))
        {
            return;
        }

        var curlVersion = request.Version.Major switch
        {
            2 => CurlHttpVersion.Version20,
            3 => CurlHttpVersion.Version30,
            _ => CurlHttpVersion.None
        };

        if (curlVersion != CurlHttpVersion.None)
        {
            SetLongOption(CurlOption.HttpVersion, (long)curlVersion);
        }
    }

    private bool Impersonate(CurlImpersonateHandlerOptions options)
    {
        var browserProfile = CurlImpersonateBrowserProfileSelector.Resolve(options.BrowserProfile);

        if (CurlImpersonateCustomProfile.TryGet(browserProfile, out var customProfile))
        {
            ApplyCustomFingerprint(customProfile);
            return false;
        }

        using var target = new NativeUtf8String(browserProfile.ToCurlTarget());
        // curl_easy_impersonate applies the TLS/HTTP fingerprint. With default
        // headers enabled, it also seeds browser headers in curl's intended order.
        var result = CurlNativeMethods.EasyImpersonate(handle, target.Pointer, options.UseBrowserHeaders ? 1 : 0);
        CurlNativeMethods.ThrowIfError(result, "curl_easy_impersonate");

        return options.UseBrowserHeaders;
    }

    private void ApplyCustomFingerprint(CurlImpersonateCustomProfile profile)
    {
        SetJa3Options(profile);
        SetExtraFingerprintOptions(profile);
        SetAkamaiOptions(profile.Akamai);
    }

    private void SetJa3Options(CurlImpersonateCustomProfile profile)
    {
        var ja3Parts = profile.Ja3.Split(',');

        if (ja3Parts.Length != 5)
        {
            throw new InvalidOperationException($"Invalid JA3 fingerprint: {profile.Ja3}");
        }

        SetLongOption(CurlOption.SslVersion, CurlSslVersionTlsV12 | CurlSslVersionMaxDefault);
        SetStringOption(CurlOption.SslCipherList, MapJa3Values(ja3Parts[1], TlsCipherNames, ":"));

        var extensions = ja3Parts[2];
        ToggleExtensions(ReadJa3IntSet(extensions), profile);
        SetStringOption(CurlOption.TlsExtensionOrder, StripTrailingPaddingExtension(extensions));
        SetStringOption(CurlOption.SslEcCurves, MapJa3Values(ja3Parts[3], TlsEcCurveNames, ":"));

        if (ja3Parts[4] != "0")
        {
            throw new InvalidOperationException(
                $"Unsupported JA3 EC point format list '{ja3Parts[4]}'. Only uncompressed points are supported.");
        }
    }

    private void SetExtraFingerprintOptions(CurlImpersonateCustomProfile profile)
    {
        if (profile.TlsSignatureAlgorithms.Count > 0)
        {
            SetStringOption(CurlOption.SslSigHashAlgs, string.Join(",", profile.TlsSignatureAlgorithms));
        }

        SetLongOption(CurlOption.SslVersion, CurlSslVersionTlsV12 | CurlSslVersionMaxDefault);
        SetLongOption(CurlOption.TlsGrease, profile.TlsGrease ? 1 : 0);
        SetLongOption(CurlOption.SslPermuteExtensions, 0);

        if (!string.IsNullOrWhiteSpace(profile.TlsCertCompression))
        {
            SetStringOption(CurlOption.SslCertCompression, profile.TlsCertCompression);
        }

        if (profile.Http2StreamWeight.HasValue)
        {
            SetLongOption(CurlOption.StreamWeight, profile.Http2StreamWeight.Value);
        }

        if (profile.Http2StreamExclusive.HasValue)
        {
            SetLongOption(CurlOption.StreamExclusive, profile.Http2StreamExclusive.Value ? 1 : 0);
        }

        if (profile.Http2NoPriority)
        {
            SetLongOption(CurlOption.Http2NoPriority, 1);
        }
    }

    private void SetAkamaiOptions(string akamai)
    {
        var parts = akamai.Split('|');

        if (parts.Length != 4)
        {
            throw new InvalidOperationException($"Invalid Akamai HTTP/2 fingerprint: {akamai}");
        }

        SetLongOption(CurlOption.HttpVersion, (long)CurlHttpVersion.Version20);
        SetStringOption(CurlOption.Http2Settings, parts[0].Replace(',', ';'));
        SetLongOption(CurlOption.Http2WindowUpdate, long.Parse(parts[1]));

        if (parts[2] != "0")
        {
            SetStringOption(CurlOption.Http2Streams, parts[2]);
        }

        SetStringOption(CurlOption.Http2PseudoHeadersOrder, parts[3].Replace(",", string.Empty));
    }

    private void ToggleExtensions(IReadOnlySet<int> extensionIds, CurlImpersonateCustomProfile profile)
    {
        foreach (var extensionId in extensionIds)
        {
            if (!DefaultEnabledTlsExtensions.Contains(extensionId))
            {
                ToggleExtension(extensionId, enable: true, profile);
            }
        }

        foreach (var extensionId in DefaultEnabledTlsExtensions)
        {
            if (!extensionIds.Contains(extensionId))
            {
                ToggleExtension(extensionId, enable: false, profile);
            }
        }
    }

    private void ToggleExtension(int extensionId, bool enable, CurlImpersonateCustomProfile profile)
    {
        switch (extensionId)
        {
            case 0:
            case 10:
            case 11:
            case 13:
            case 23:
            case 43:
            case 45:
            case 51:
            case 65281:
                return;
            case 5:
                if (enable)
                {
                    SetLongOption(CurlOption.TlsStatusRequest, 1);
                }

                return;
            case 16:
                SetLongOption(CurlOption.SslEnableAlpn, enable ? 1 : 0);
                return;
            case 18:
                if (enable)
                {
                    SetLongOption(CurlOption.TlsSignedCertTimestamps, 1);
                }

                return;
            case 21:
                return;
            case 27:
                SetStringOption(CurlOption.SslCertCompression,
                    enable ? profile.TlsCertCompression ?? "brotli" : string.Empty);
                return;
            case 35:
                SetLongOption(CurlOption.SslEnableTicket, enable ? 1 : 0);
                return;
            default:
                throw new InvalidOperationException(
                    $"TLS extension {extensionId} cannot be toggled for curl-impersonate custom profiles.");
        }
    }

    private static string StripTrailingPaddingExtension(string extensions)
        => extensions.EndsWith("-21", StringComparison.Ordinal) ? extensions[..^3] : extensions;

    private static IReadOnlySet<int> ReadJa3IntSet(string value)
    {
        var result = new HashSet<int>();

        foreach (var part in value.Split('-', StringSplitOptions.RemoveEmptyEntries))
        {
            result.Add(int.Parse(part));
        }

        return result;
    }

    private static string MapJa3Values(string value, IReadOnlyDictionary<int, string> map, string separator)
    {
        var mapped = new List<string>();

        foreach (var part in value.Split('-', StringSplitOptions.RemoveEmptyEntries))
        {
            var id = int.Parse(part);

            if (!map.TryGetValue(id, out var name))
            {
                throw new InvalidOperationException($"JA3 value {id} is not supported by this curl-impersonate wrapper.");
            }

            mapped.Add(name);
        }

        return string.Join(separator, mapped);
    }

    private void SetTimeouts(CurlImpersonateHandlerOptions options)
    {
        if (options.ConnectTimeout > TimeSpan.Zero && options.ConnectTimeout != Timeout.InfiniteTimeSpan)
        {
            SetLongOption(CurlOption.ConnectTimeoutMs, (long)options.ConnectTimeout.TotalMilliseconds);
        }

        if (options.Timeout > TimeSpan.Zero && options.Timeout != Timeout.InfiniteTimeSpan)
        {
            SetLongOption(CurlOption.TimeoutMs, (long)options.Timeout.TotalMilliseconds);
        }
    }

    private void SetProxy(CurlImpersonateHandlerOptions options)
    {
        if (options.ProxyUri is null)
        {
            return;
        }

        SetStringOption(CurlOption.Proxy, options.ProxyUri.ToString());

        if (options.ProxyUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
        {
            // HTTPS proxies are typically configured by IP address, which often
            // does not match the hostname on the proxy certificate. Keep this
            // independent from destination certificate validation.
            SetLongOption(CurlOption.ProxySslVerifyPeer, 0);
            SetLongOption(CurlOption.ProxySslVerifyHost, 0);
        }

        if (options.ProxyCredentials is not null)
        {
            SetStringOption(CurlOption.ProxyUserPwd,
                $"{options.ProxyCredentials.UserName}:{options.ProxyCredentials.Password}");
        }
    }

    private void SetCertificateValidation(CurlImpersonateHandlerOptions options)
    {
        if (!options.IgnoreCertificateValidation)
        {
            if (OperatingSystem.IsWindows())
            {
                SetLongOption(CurlOption.SslOptions, CurlSslOptions.NativeCa);
            }

            return;
        }

        SetLongOption(CurlOption.SslVerifyPeer, 0);
        SetLongOption(CurlOption.SslVerifyHost, 0);
    }

    private void ConfigureMethod(HttpRequestMessage request)
    {
        if (request.Method == HttpMethod.Head)
        {
            SetLongOption(CurlOption.NoBody, 1);
        }
        else if (request.Method == HttpMethod.Post)
        {
            SetLongOption(CurlOption.Post, 1);
        }
        else if (request.Method != HttpMethod.Get)
        {
            SetStringOption(CurlOption.CustomRequest, request.Method.Method);
        }
    }

    private void ConfigureRequestBody(byte[] body)
    {
        if (requestBodyHandle.IsAllocated)
        {
            requestBodyHandle.Free();
        }

        if (body.Length > 0)
        {
            requestBodyHandle = GCHandle.Alloc(body, GCHandleType.Pinned);
            SetPointerOption(CurlOption.PostFields, requestBodyHandle.AddrOfPinnedObject());
        }
        else
        {
            SetPointerOption(CurlOption.PostFields, 0);
        }

        SetLongOption(CurlOption.PostFieldSizeLarge, body.Length);
    }

    private void ConfigureHeaders(HttpRequestMessage request, CurlImpersonateHandlerOptions options,
        bool browserHeadersSeeded)
    {
        AppendHeaders(request.Headers, browserHeadersSeeded);

        if (options.UseCookies
            && request.RequestUri is not null
            && !request.Headers.Contains("Cookie"))
        {
            var cookieHeader = BuildCookieHeader(options, request.RequestUri);
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                AppendHeader($"Cookie: {cookieHeader}");
            }
        }

        if (request.Content is not null)
        {
            AppendHeaders(request.Content.Headers, browserHeadersSeeded);
        }

        AppendBrowserHeaderCorrections(request, browserHeadersSeeded);

        if (headerList != 0)
        {
            // libcurl reads this linked list during perform; ownership remains
            // with us and is released through curl_slist_free_all in Dispose.
            SetPointerOption(CurlOption.HttpHeader, headerList);
        }
    }

    private void AppendHeaders(HttpHeaders headers, bool browserHeadersSeeded)
    {
        foreach (var header in headers.NonValidated)
        {
            if (CurlHeaderFilters.ShouldSkipRequestHeader(header.Key, browserHeadersSeeded))
            {
                continue;
            }

            // Parsed User-Agent products and comments form one space-separated field.
            if (header.Key.Equals("User-Agent", StringComparison.OrdinalIgnoreCase))
            {
                AppendHeader($"{header.Key}: {string.Join(" ", header.Value)}");
                continue;
            }

            foreach (var value in header.Value)
            {
                AppendHeader($"{header.Key}: {value}");
            }
        }
    }

    private void AppendBrowserHeaderCorrections(HttpRequestMessage request, bool browserHeadersSeeded)
    {
        if (!browserHeadersSeeded || request.Method != HttpMethod.Post)
        {
            return;
        }

        AppendHeader("Sec-Fetch-Mode: cors");
    }

    private static string BuildCookieHeader(CurlImpersonateHandlerOptions options, Uri uri)
    {
        var cookies = options.CookieContainer.GetCookies(uri);

        if (cookies.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();

        foreach (var cookie in cookies)
        {
            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie);
        }

        return builder.ToString();
    }

    private void AppendHeader(string header)
    {
        var ptr = AllocUtf8(header);
        headerList = CurlNativeMethods.SlistAppend(headerList, ptr);

        if (headerList == 0)
        {
            throw new InvalidOperationException("curl_slist_append failed");
        }
    }

    private void SetStringOption(CurlOption option, string value)
    {
        SetPointerOption(option, AllocUtf8(value));
    }

    private void SetLongOption(CurlOption option, long value)
    {
        CurlNativeMethods.ThrowIfError(
            CurlNativeMethods.EasySetOpt(handle, option, value),
            $"curl_easy_setopt({option})");
    }

    private void SetPointerOption(CurlOption option, nint value)
    {
        CurlNativeMethods.ThrowIfError(
            CurlNativeMethods.EasySetOpt(handle, option, value),
            $"curl_easy_setopt({option})");
    }

    private nint AllocUtf8(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var ptr = Marshal.AllocHGlobal(bytes.Length + 1);

        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            Marshal.WriteByte(ptr, bytes.Length, 0);
            nativeStrings.Add(ptr);
            return ptr;
        }
        catch
        {
            Marshal.FreeHGlobal(ptr);
            throw;
        }
    }

    private string? GetErrorMessage()
    {
        var index = Array.IndexOf(errorBuffer, (byte)0);
        return index <= 0 ? null : Encoding.UTF8.GetString(errorBuffer, 0, index);
    }

    private static nuint OnWrite(nint buffer, nuint size, nuint nmemb, nint userData)
    {
        var context = GetContext(userData);

        if (context.CancellationToken.IsCancellationRequested)
        {
            return 0;
        }

        var byteCount = checked((int)(size * nmemb));

        if (context.ReadResponseContent && byteCount > 0)
        {
            var bytes = new byte[byteCount];
            Marshal.Copy(buffer, bytes, 0, byteCount);
            context.Body.Write(bytes, 0, bytes.Length);
        }

        return size * nmemb;
    }

    private static nuint OnHeader(nint buffer, nuint size, nuint nmemb, nint userData)
    {
        var context = GetContext(userData);

        if (context.CancellationToken.IsCancellationRequested)
        {
            return 0;
        }

        var byteCount = checked((int)(size * nmemb));
        var bytes = new byte[byteCount];
        Marshal.Copy(buffer, bytes, 0, byteCount);
        var headerLine = Encoding.UTF8.GetString(bytes).TrimEnd('\r', '\n');
        context.AddHeaderLine(headerLine);

        return size * nmemb;
    }

    private static int OnProgress(nint clientp, long downloadTotal, long downloadNow, long uploadTotal, long uploadNow)
        => GetContext(clientp).CancellationToken.IsCancellationRequested ? 1 : 0;

    private static int OnDebug(nint handle, CurlDebugInfoType type, nint data, nuint size, nint userData)
    {
        if (type != CurlDebugInfoType.HeaderOut || size == 0)
        {
            return 0;
        }

        var context = GetContext(userData);
        var bytes = new byte[checked((int)size)];
        Marshal.Copy(data, bytes, 0, bytes.Length);
        context.ReportRequestHeaders(Encoding.UTF8.GetString(bytes));
        return 0;
    }

    private static CurlRequestContext GetContext(nint userData)
    {
        var handle = GCHandle.FromIntPtr(userData);

        if (handle.Target is not CurlRequestContext context)
        {
            throw new InvalidOperationException("Invalid curl callback context");
        }

        return context;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        if (headerList != 0)
        {
            CurlNativeMethods.SlistFreeAll(headerList);
            headerList = 0;
        }

        foreach (var ptr in nativeStrings)
        {
            Marshal.FreeHGlobal(ptr);
        }

        nativeStrings.Clear();

        if (requestBodyHandle.IsAllocated)
        {
            requestBodyHandle.Free();
        }

        if (handle != 0)
        {
            CurlNativeMethods.EasyCleanup(handle);
        }

        if (errorBufferHandle.IsAllocated)
        {
            errorBufferHandle.Free();
        }

        if (contextHandle.IsAllocated)
        {
            contextHandle.Free();
        }
    }

    private sealed class NativeUtf8String : IDisposable
    {
        public nint Pointer { get; }

        public NativeUtf8String(string value)
        {
            Pointer = Marshal.StringToCoTaskMemUTF8(value);
        }

        public void Dispose()
        {
            if (Pointer != 0)
            {
                Marshal.FreeCoTaskMem(Pointer);
            }
        }
    }
}

internal sealed class CurlRequestContext(
    CancellationToken cancellationToken,
    bool readResponseContent,
    Action<string>? requestHeadersCallback) : IDisposable
{
    private readonly List<string> headers = [];

    public CancellationToken CancellationToken { get; } = cancellationToken;

    public bool ReadResponseContent { get; } = readResponseContent;

    public Action<string>? RequestHeadersCallback { get; } = requestHeadersCallback;

    public MemoryStream Body { get; } = new();

    private int StatusCode { get; set; }

    public void AddHeaderLine(string headerLine)
    {
        if (string.IsNullOrWhiteSpace(headerLine))
        {
            return;
        }

        if (headerLine.StartsWith("HTTP/", StringComparison.OrdinalIgnoreCase))
        {
            StatusCode = ParseStatusCode(headerLine);
            headers.Clear();
            return;
        }

        headers.Add(headerLine);
    }

    public CurlResponseData BuildResponse(Version? httpVersion)
        => new(StatusCode, Body.ToArray(), [.. headers], httpVersion);

    public void ReportRequestHeaders(string requestHeaders)
    {
        try
        {
            RequestHeadersCallback?.Invoke(requestHeaders);
        }
        catch
        {
            // Exceptions must not cross the unmanaged callback boundary.
        }
    }

    public void Dispose()
        => Body.Dispose();

    private static int ParseStatusCode(string headerLine)
    {
        var firstSpace = headerLine.IndexOf(' ');

        if (firstSpace < 0 || firstSpace + 4 > headerLine.Length)
        {
            return 0;
        }

        return int.TryParse(headerLine.AsSpan(firstSpace + 1, 3), out var statusCode)
            ? statusCode
            : 0;
    }
}

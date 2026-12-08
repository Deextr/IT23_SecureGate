namespace SecureGate1.Services;

public sealed record ParsedUserAgent(string DeviceName, string BrowserName, string Fingerprint);

public static class UserAgentParser
{
    public static ParsedUserAgent Parse(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return new ParsedUserAgent("Unknown device", "Unknown browser", "Unknown device|Unknown browser");

        var ua = userAgent.Trim();
        var device = DetectDevice(ua);
        var browser = DetectBrowser(ua);
        return new ParsedUserAgent(device, browser, $"{device}|{browser}");
    }

    private static string DetectDevice(string ua)
    {
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            return "iPhone (iOS)";
        if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase))
            return "iPad (iPadOS)";
        if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
            return ua.Contains("Mobile", StringComparison.OrdinalIgnoreCase) ? "Android Phone" : "Android Tablet";
        if (ua.Contains("Windows NT", StringComparison.OrdinalIgnoreCase))
            return "Windows PC";
        if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) || ua.Contains("Mac OS X", StringComparison.OrdinalIgnoreCase))
            return "Mac (macOS)";
        if (ua.Contains("CrOS", StringComparison.OrdinalIgnoreCase))
            return "Chromebook";
        if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase))
            return "Linux PC";
        if (ua.Contains("curl", StringComparison.OrdinalIgnoreCase) || ua.Contains("PowerShell", StringComparison.OrdinalIgnoreCase))
            return "CLI / Script Client";
        return "Unknown device";
    }

    private static string DetectBrowser(string ua)
    {
        if (ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Edge/", StringComparison.OrdinalIgnoreCase))
            return "Microsoft Edge";
        if (ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Opera", StringComparison.OrdinalIgnoreCase))
            return "Opera";
        if (ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase) && !ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase))
            return "Google Chrome";
        if (ua.Contains("Firefox/", StringComparison.OrdinalIgnoreCase))
            return "Mozilla Firefox";
        if (ua.Contains("Safari/", StringComparison.OrdinalIgnoreCase) && !ua.Contains("Chrome/", StringComparison.OrdinalIgnoreCase))
            return "Apple Safari";
        if (ua.Contains("curl", StringComparison.OrdinalIgnoreCase))
            return "curl";
        return "Web Browser";
    }
}


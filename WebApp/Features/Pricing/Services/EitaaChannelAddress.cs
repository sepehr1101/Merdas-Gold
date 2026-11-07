namespace MerdasGold.Features.Pricing.Services;

public static class EitaaChannelAddress
{
    public static bool TryNormalize(string? input, out string channel)
    {
        channel = (input ?? "").Trim();
        if (channel.StartsWith("eitaa.com/", StringComparison.OrdinalIgnoreCase))
            channel = "https://" + channel;
        if (channel.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(channel, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("https" or "http")
                || !uri.Host.Equals("eitaa.com", StringComparison.OrdinalIgnoreCase)
                || !uri.IsDefaultPort || uri.UserInfo.Length > 0
                || uri.Query.Length > 0 || uri.Fragment.Length > 0)
                return false;
            channel = uri.AbsolutePath.Trim('/');
        }
        channel = channel.TrimStart('@');
        return channel.Length is > 0 and <= 100
            && channel.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }
}

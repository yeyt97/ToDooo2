namespace Reminders.Core;

public sealed class ICloudRegion
{
    public static ICloudRegion Worldwide { get; } = new("global", "icloud.com", "USA");
    public static ICloudRegion MainlandChina { get; } = new("china", "icloud.com.cn", "CHN");

    private ICloudRegion(string id, string domain, string accountCountry)
    {
        Id = id;
        Domain = domain;
        AccountCountry = accountCountry;
    }

    public string Id { get; }
    public string Domain { get; }
    public string Origin => "https://www." + Domain;
    public string RemindersUrl => Origin + "/reminders/";
    public string SetupHost => "setup." + Domain;
    internal string SetupEndpoint => "https://" + SetupHost + "/setup/ws/1";
    internal string AccountCountry { get; }

    public static ICloudRegion? Find(string? id) => id switch
    {
        "global" => Worldwide,
        "china" => MainlandChina,
        _ => null
    };

    private static bool IsDomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    private static bool IsSecure(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0;

    public bool IsAppleHost(string host) => IsDomain(host, "apple.com") || IsDomain(host, Domain);
    public bool IsAppleUri(Uri uri) => IsSecure(uri) && IsAppleHost(uri.Host);
    public bool IsSetupUri(Uri uri) => IsSecure(uri) && uri.Host == SetupHost;
    internal bool IsCloudKitUri(Uri uri) => IsSecure(uri) && IsDomain(uri.Host, Domain);
}

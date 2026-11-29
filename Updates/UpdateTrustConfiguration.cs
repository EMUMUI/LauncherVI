using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace LauncherVI.Updates;

public sealed class UpdateTrustConfiguration
{
    private static readonly Lazy<UpdateTrustConfiguration> Build = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    private readonly string _manifestPublicKeyPem;
    private readonly Uri[] _feedUris;

    private UpdateTrustConfiguration(string publicKeyPem, Uri[] feeds)
        => (_manifestPublicKeyPem, _feedUris) = (publicKeyPem, feeds);

    public static UpdateTrustConfiguration Compiled => Build.Value;
    public bool IsConfigured => _feedUris.Length == 2 && _manifestPublicKeyPem.Length != 0;
    public IReadOnlyList<Uri> FeedUris => Array.AsReadOnly((Uri[])_feedUris.Clone());

    internal string ManifestPublicKeyPem => _manifestPublicKeyPem;
    internal string Channel => "stable";

    internal static UpdateTrustConfiguration ForTesting(string publicKeyPem, IEnumerable<Uri> feedUris)
        => Validate(publicKeyPem, feedUris);

    private static UpdateTrustConfiguration Load()
    {
        using Stream stream = typeof(UpdateTrustConfiguration).Assembly
            .GetManifestResourceStream("LauncherVI.Updates.Trust.json")
            ?? throw new InvalidOperationException("The release does not contain its compiled update trust resource.");
        if (stream.Length is < 1 or > 32768) throw new InvalidDataException("Compiled update trust resource has an invalid size.");
        using JsonDocument document = JsonDocument.Parse(stream);
        JsonElement root = document.RootElement;
        RequireExactProperties(root, "schema", "channel", "manifestPublicKeyPem", "feedUris");
        if (root.GetProperty("schema").GetInt32() != 1 || root.GetProperty("channel").GetString() != "stable")
            throw new InvalidDataException("Compiled update trust schema or channel is unsupported.");
        if (root.GetProperty("feedUris").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Compiled feed list is invalid.");
        string publicKey = root.GetProperty("manifestPublicKeyPem").GetString() ?? string.Empty;
        string[] feedValues = root.GetProperty("feedUris").EnumerateArray().Select(item => item.GetString() ?? string.Empty).ToArray();
        if (publicKey.Length == 0 && feedValues.Length == 0) return new UpdateTrustConfiguration(string.Empty, []);
        if (publicKey.Length == 0 || feedValues.Length != 2 || feedValues.Any(string.IsNullOrEmpty))
            throw new InvalidDataException("Update trust must contain both the public key and exactly two feeds, or remain fully unconfigured.");
        return Validate(publicKey, feedValues.Select(value => new Uri(value, UriKind.Absolute)));
    }

    private static UpdateTrustConfiguration Validate(string publicKeyPem, IEnumerable<Uri> feeds)
    {
        using RSA rsa = RSA.Create();
        rsa.ImportFromPem(publicKeyPem);
        if (rsa.KeySize < 2048) throw new InvalidDataException("Update manifest RSA key must be at least 2048 bits.");
        Uri[] endpoints = feeds.ToArray();
        if (endpoints.Length != 2 || endpoints.Distinct().Count() != 2)
            throw new InvalidDataException("Exactly two different trusted update feeds are required.");
        foreach (Uri endpoint in endpoints) ValidateFeedUri(endpoint);
        return new UpdateTrustConfiguration(publicKeyPem, endpoints);
    }

    internal static Uri ValidateFeedUri(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)
            || !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                @"\A/api/launcher/updates/stable/latest\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            throw new InvalidDataException("Trusted feeds must be exact stable-channel HTTPS endpoints.");
        return uri;
    }

    private static void RequireExactProperties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Trust resource must be a JSON object.");
        var expected = new HashSet<string>(names, StringComparer.Ordinal);
        foreach (JsonProperty property in value.EnumerateObject())
            if (!expected.Remove(property.Name)) throw new InvalidDataException("Trust resource contains unknown or duplicate fields.");
        if (expected.Count != 0) throw new InvalidDataException("Trust resource is missing required fields.");
    }
}

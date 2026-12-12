using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RynSpeed.VPN;

public sealed record VpnProfileInfo(string Id, string Name, string CountryCode, string Endpoint, bool FullTunnel);

/// <summary>Imported WireGuard files. The file (with its private key) is encrypted with Windows DPAPI (current user).</summary>
public sealed class VpnProfileStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RYN-AI-Speed.vpn.v1");

    private readonly string _dir;
    private readonly string _indexPath;
    private readonly Lock _sync = new();

    public VpnProfileStore(string? directory = null)
    {
        _dir = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RYN-AI-Speed", "vpn");
        Directory.CreateDirectory(_dir);
        _indexPath = Path.Combine(_dir, "index.json");
    }

    public IReadOnlyList<VpnProfileInfo> List()
    {
        lock (_sync)
        {
            return ReadIndex();
        }
    }

    public VpnProfileInfo Import(string displayName, string text)
    {
        var parsed = WireGuardConfigParser.Parse(text);
        lock (_sync)
        {
            var id = Guid.NewGuid().ToString("N");
            var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Entropy, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Path.Combine(_dir, id + ".bin"), blob);

            var name = displayName.EndsWith(".conf", StringComparison.OrdinalIgnoreCase) ? displayName[..^5] : displayName;
            var clean = new StringBuilder();
            foreach (var c in name)
                clean.Append((char.IsLetterOrDigit(c) || c is ' ' or '.' or '_' or '-') ? c : '_');
            var finalName = clean.Length == 0 ? "server" : clean.ToString(0, Math.Min(clean.Length, 60));

            var profile = new VpnProfileInfo(
                id,
                finalName,
                CountryCatalog.GuessFromName(displayName),
                $"{parsed.EndpointHost}:{parsed.EndpointPort}",
                parsed.FullTunnel);
            var all = ReadIndex();
            all.Add(profile);
            WriteIndex(all);
            return profile;
        }
    }

    public string? ReadConfig(string id)
    {
        if (!IsValidId(id)) return null;
        lock (_sync)
        {
            var path = Path.Combine(_dir, id + ".bin");
            if (!File.Exists(path)) return null;
            var raw = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
    }

    public void Delete(string id)
    {
        if (!IsValidId(id)) return;
        lock (_sync)
        {
            try
            {
                File.Delete(Path.Combine(_dir, id + ".bin"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the index entry is removed anyway; a leftover encrypted blob is harmless
            }
            var all = ReadIndex();
            all.RemoveAll(p => p.Id == id);
            WriteIndex(all);
        }
    }

    private static bool IsValidId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigit);

    private List<VpnProfileInfo> ReadIndex()
    {
        try
        {
            if (!File.Exists(_indexPath)) return [];
            return JsonSerializer.Deserialize<List<VpnProfileInfo>>(File.ReadAllText(_indexPath)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private void WriteIndex(List<VpnProfileInfo> items)
    {
        var tmp = _indexPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(items));
        File.Move(tmp, _indexPath, overwrite: true);
    }
}

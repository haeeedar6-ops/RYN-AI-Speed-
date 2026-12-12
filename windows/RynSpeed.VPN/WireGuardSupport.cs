using System.Text;

namespace RynSpeed.VPN;

public sealed record ParsedWireGuardConfig(string EndpointHost, int EndpointPort, bool FullTunnel);

/// <summary>
/// Strict validator for imported WireGuard files: only documented keys, no scripts (PostUp/PreUp...),
/// exactly one [Interface] and one [Peer], values limited to a safe character set.
/// </summary>
public static class WireGuardConfigParser
{
    private const int MaxChars = 16_384;
    private static readonly HashSet<string> InterfaceKeys = ["privatekey", "address", "dns", "mtu", "listenport"];
    private static readonly HashSet<string> PeerKeys = ["publickey", "presharedkey", "endpoint", "allowedips", "persistentkeepalive"];

    public static ParsedWireGuardConfig Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxChars)
            throw new ArgumentException("ملف الإعداد فارغ أو كبير جداً");

        var section = string.Empty;
        var interfaces = 0;
        var peers = 0;
        var iface = new Dictionary<string, string>();
        var peer = new Dictionary<string, string>();

        foreach (var raw in text.Split('\n'))
        {
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw[..hash] : raw).Trim();
            if (line.Length == 0) continue;

            if (line[0] == '[')
            {
                switch (line.ToLowerInvariant())
                {
                    case "[interface]":
                        section = "i";
                        interfaces++;
                        break;
                    case "[peer]":
                        section = "p";
                        peers++;
                        break;
                    default:
                        throw new ArgumentException($"قسم غير معروف: {line}");
                }
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0) throw new ArgumentException($"سطر غير صالح: {line}");
            var key = line[..eq].Trim().ToLowerInvariant();
            var value = line[(eq + 1)..].Trim();
            if (!IsSafeValue(value)) throw new ArgumentException($"قيمة تحتوي أحرفاً غير مسموحة في {key}");

            if (section == "i")
            {
                if (!InterfaceKeys.Contains(key)) throw new ArgumentException($"مفتاح غير مسموح في [Interface]: {key}");
                iface[key] = value;
            }
            else if (section == "p")
            {
                if (!PeerKeys.Contains(key)) throw new ArgumentException($"مفتاح غير مسموح في [Peer]: {key}");
                peer[key] = value;
            }
            else
            {
                throw new ArgumentException("سطر خارج أي قسم");
            }
        }

        if (interfaces != 1 || peers != 1)
            throw new ArgumentException("يجب أن يحتوي الملف على [Interface] واحد و[Peer] واحد");
        if (!IsKey(iface.GetValueOrDefault("privatekey"))) throw new ArgumentException("PrivateKey غير صالح");
        if (string.IsNullOrWhiteSpace(iface.GetValueOrDefault("address"))) throw new ArgumentException("Address مفقود");
        if (!IsKey(peer.GetValueOrDefault("publickey"))) throw new ArgumentException("PublicKey غير صالح");
        if (peer.TryGetValue("presharedkey", out var psk) && !IsKey(psk)) throw new ArgumentException("PresharedKey غير صالح");

        var endpoint = peer.GetValueOrDefault("endpoint") ?? throw new ArgumentException("Endpoint مفقود");
        var idx = endpoint.LastIndexOf(':');
        if (idx <= 0 || idx >= endpoint.Length - 1) throw new ArgumentException("Endpoint يجب أن يكون host:port");
        var host = endpoint[..idx];
        if (!int.TryParse(endpoint[(idx + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
            throw new ArgumentException("منفذ Endpoint غير صالح");
        if (!IsHost(host)) throw new ArgumentException("عنوان Endpoint غير صالح");

        var fullTunnel = (peer.GetValueOrDefault("allowedips") ?? string.Empty)
            .Split(',')
            .Select(x => x.Trim())
            .Contains("0.0.0.0/0");
        return new ParsedWireGuardConfig(host, port, fullTunnel);
    }

    private static bool IsKey(string? value)
    {
        if (value is null || value.Length != 44 || value[43] != '=') return false;
        for (var i = 0; i < 43; i++)
        {
            var c = value[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c == '+' || c == '/')) return false;
        }
        return true;
    }

    private static bool IsSafeValue(string value)
    {
        foreach (var c in value)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || ".:/,+=[] _-".Contains(c))) return false;
        }
        return true;
    }

    private static bool IsHost(string host)
    {
        if (host.Length is 0 or > 253) return false;
        if (host[0] == '[')
        {
            if (host[^1] != ']' || host.Length < 3) return false;
            return host[1..^1].All(c => char.IsAsciiHexDigit(c) || c == ':');
        }
        return host.All(c => char.IsAsciiLetterOrDigit(c) || c == '.' || c == '-');
    }
}

public static class CountryCatalog
{
    public const string Unknown = "XX";

    private static readonly Dictionary<string, (string Ar, string En)> Names = new()
    {
        ["US"] = ("الولايات المتحدة", "United States"), ["GB"] = ("بريطانيا", "United Kingdom"),
        ["DE"] = ("ألمانيا", "Germany"), ["FR"] = ("فرنسا", "France"), ["NL"] = ("هولندا", "Netherlands"),
        ["SE"] = ("السويد", "Sweden"), ["CH"] = ("سويسرا", "Switzerland"), ["CA"] = ("كندا", "Canada"),
        ["JP"] = ("اليابان", "Japan"), ["SG"] = ("سنغافورة", "Singapore"), ["TR"] = ("تركيا", "Turkey"),
        ["AE"] = ("الإمارات", "United Arab Emirates"), ["SA"] = ("السعودية", "Saudi Arabia"), ["EG"] = ("مصر", "Egypt"),
        ["IT"] = ("إيطاليا", "Italy"), ["ES"] = ("إسبانيا", "Spain"), ["PL"] = ("بولندا", "Poland"),
        ["RO"] = ("رومانيا", "Romania"), ["FI"] = ("فنلندا", "Finland"), ["NO"] = ("النرويج", "Norway"),
        ["AU"] = ("أستراليا", "Australia"), ["BR"] = ("البرازيل", "Brazil"), ["IN"] = ("الهند", "India"),
        ["KR"] = ("كوريا الجنوبية", "South Korea"), ["HK"] = ("هونغ كونغ", "Hong Kong"), ["IE"] = ("أيرلندا", "Ireland"),
        ["AT"] = ("النمسا", "Austria"), ["BE"] = ("بلجيكا", "Belgium"), ["DK"] = ("الدنمارك", "Denmark"),
        ["CZ"] = ("التشيك", "Czechia"), ["UA"] = ("أوكرانيا", "Ukraine"), ["ZA"] = ("جنوب أفريقيا", "South Africa"),
        ["MX"] = ("المكسيك", "Mexico"), ["AR"] = ("الأرجنتين", "Argentina"), ["PT"] = ("البرتغال", "Portugal"),
        ["GR"] = ("اليونان", "Greece"), ["HU"] = ("المجر", "Hungary"), ["BG"] = ("بلغاريا", "Bulgaria"),
        ["LU"] = ("لوكسمبورغ", "Luxembourg"), ["LV"] = ("لاتفيا", "Latvia"), ["LT"] = ("ليتوانيا", "Lithuania"),
        ["EE"] = ("إستونيا", "Estonia"), ["IS"] = ("آيسلندا", "Iceland"), ["NZ"] = ("نيوزيلندا", "New Zealand"),
        ["MY"] = ("ماليزيا", "Malaysia"), ["TH"] = ("تايلاند", "Thailand"), ["ID"] = ("إندونيسيا", "Indonesia"),
        ["PH"] = ("الفلبين", "Philippines"), ["VN"] = ("فيتنام", "Vietnam"), ["TW"] = ("تايوان", "Taiwan"),
        ["CL"] = ("تشيلي", "Chile"), ["CO"] = ("كولومبيا", "Colombia"), ["RS"] = ("صربيا", "Serbia"),
        ["SK"] = ("سلوفاكيا", "Slovakia"), ["SI"] = ("سلوفينيا", "Slovenia"), ["HR"] = ("كرواتيا", "Croatia"),
        ["AL"] = ("ألبانيا", "Albania"), ["MD"] = ("مولدوفا", "Moldova"), ["CY"] = ("قبرص", "Cyprus")
    };

    public static string Name(string code, bool arabic)
    {
        if (code == Unknown) return arabic ? "غير محدد" : "Unspecified";
        return Names.TryGetValue(code, out var n) ? (arabic ? n.Ar : n.En) : code;
    }

    /// <summary>"us-nyc-wg-001.conf" -> "US"; "se_sto.conf" -> "SE"; anything else -> "XX".</summary>
    public static string GuessFromName(string fileName)
    {
        var token = new StringBuilder();
        foreach (var c in fileName.ToUpperInvariant() + " ")
        {
            if (c is >= 'A' and <= 'Z')
            {
                token.Append(c);
                continue;
            }
            var candidate = token.ToString();
            token.Clear();
            if (candidate.Length == 2 && Names.ContainsKey(candidate)) return candidate;
        }
        return Unknown;
    }
}

public sealed record ExitInfo(string Ip, string? CountryCode);

public static class TraceParser
{
    /// <summary>Parses Cloudflare's /cdn-cgi/trace body ("ip=...\nloc=XX\n...").</summary>
    public static ExitInfo? Parse(string body)
    {
        var map = new Dictionary<string, string>();
        foreach (var line in body.Split('\n'))
        {
            var i = line.IndexOf('=');
            if (i > 0) map[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        if (!map.TryGetValue("ip", out var ip) || string.IsNullOrWhiteSpace(ip)) return null;
        map.TryGetValue("loc", out var loc);
        return new ExitInfo(ip, loc is { Length: 2 } ? loc.ToUpperInvariant() : null);
    }
}

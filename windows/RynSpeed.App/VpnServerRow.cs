using RynSpeed.VPN;

namespace RynSpeed.App;

/// <summary>One line of the servers list.</summary>
public sealed class VpnServerRow(VpnProfileInfo info)
{
    public VpnProfileInfo Info { get; } = info;

    public override string ToString() =>
        $"[{Info.CountryCode}]  {CountryCatalog.Name(Info.CountryCode, Loc.Arabic)}  —  {Info.Name}  —  {Info.Endpoint}"
        + (Info.FullTunnel ? string.Empty : "  (split-tunnel)");
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ParcToolkit.Network;

/// <summary>Poste vu par le plan de réveil. Reach : 2 = WinRM, 1 = PsExec, 0 = injoignable.</summary>
public sealed record WakeHost(string Name, string Ip, int Reach, bool Laptop);

/// <summary>Un réveil ne traverse pas les routeurs : choisit qui l'envoie, ce PC ou un poste allumé du même réseau.</summary>
public static class WakePlan
{
    static uint? Number(string ip) => IPAddress.TryParse(ip, out var a) && a.AddressFamily == AddressFamily.InterNetwork ? LocalNet.ToUint(a.GetAddressBytes()) : null;

    /// <summary>L'adresse est-elle dans un des réseaux « 192.0.2.0/24 » ?</summary>
    public static bool InNets(string ip, IEnumerable<string> nets) => Number(ip) is { } n && nets.Any(c =>
    {
        var p = c.Split('/');
        if (p.Length != 2 || Number(p[0]) is not { } b || !int.TryParse(p[1], out var bits) || bits is < 1 or > 32) return false;
        var mask = 0xFFFFFFFFu << (32 - bits);
        return (n & mask) == (b & mask);
    });

    /// <summary>Relais possibles, le meilleur d'abord ; vide si aucun poste allumé n'est connu dans le même réseau (même début d'adresse, sur trois nombres).</summary>
    public static List<string> Relays(string ip, IEnumerable<WakeHost> hosts, IReadOnlyCollection<string> targets)
    {
        if (Number(ip) is not { } n) return new();
        return hosts.Where(h => h.Reach > 0 && !targets.Contains(h.Name, StringComparer.OrdinalIgnoreCase) && Number(h.Ip) is { } o && (o >> 8) == (n >> 8))
            .OrderByDescending(h => h.Reach).ThenBy(h => h.Laptop).ThenBy(h => h.Name, StringComparer.OrdinalIgnoreCase).Select(h => h.Name).ToList();
    }

    /// <summary>Réseaux réels de ce PC, avec leur vrai masque.</summary>
    public static List<string> MyNets()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces().Where(i => i.OperationalStatus == OperationalStatus.Up && i.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp))
                .SelectMany(i => i.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && a.PrefixLength is > 0 and <= 32).Select(a => $"{a.Address}/{a.PrefixLength}").Distinct().ToList();
        }
        catch (NetworkInformationException) { return new(); }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using ParcToolkit.Network;

/// <summary>Agent SNMP v2c qui rejoue un relevé (Releve-Switch.ps1 ou switch-simule.txt).</summary>
sealed class FakeSwitch : IDisposable
{
    readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
    readonly Dictionary<int, List<(uint[] Oid, string Text, byte Type, byte[] Data)>> _ctx = new();
    /// <summary>Ne répond qu'en SNMP v1, comme certaines vieilles imprimantes.</summary>
    public bool OnlyV1 { get; init; }
    public int Port => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;

    public FakeSwitch(string file)
    {
        var vlan = 0;
        foreach (var line in File.ReadLines(file))
        {
            if (line.StartsWith('#')) { var i = line.IndexOf(" vlan ", StringComparison.Ordinal); vlan = i < 0 ? 0 : int.Parse(line[(i + 6)..]); continue; }
            var p = line.Split('|');
            if (p.Length != 3) continue;
            if (!_ctx.TryGetValue(vlan, out var l)) _ctx[vlan] = l = new();
            l.Add((p[0].Split('.').Select(uint.Parse).ToArray(), p[0], Convert.ToByte(p[1], 16), Convert.FromHexString(p[2])));
        }
        foreach (var l in _ctx.Values) l.Sort((a, b) => Compare(a.Oid, b.Oid));
        _ = Task.Run(Serve);
    }

    static int Compare(uint[] a, uint[] b)
    {
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return a.Length.CompareTo(b.Length);
    }

    async Task Serve()
    {
        while (true)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(); } catch { return; }
            var d = r.Buffer;
            int pos = 0;
            Ber.Enter(d, ref pos, out _);
            var version = Ber.ReadInt(d, ref pos);
            if (OnlyV1 && version != 0) continue;
            var community = Encoding.UTF8.GetString(Ber.ReadBytes(d, ref pos)).Split('@');
            if (community[0] != "essai") continue;
            var type = Ber.Enter(d, ref pos, out _);
            var id = Ber.ReadInt(d, ref pos); Ber.ReadInt(d, ref pos); var max = (int)Ber.ReadInt(d, ref pos);
            Ber.Enter(d, ref pos, out var end);
            var data = _ctx.GetValueOrDefault(community.Length > 1 ? int.Parse(community[1]) : 0) ?? new();
            var vars = new List<byte[]>();
            var error = 0;
            while (pos < end)
            {
                Ber.Enter(d, ref pos, out var next);
                Ber.Read(d, ref pos, out var s, out var l);
                var oid = Ber.DecodeOid(d, s, l);
                pos = next;
                var key = oid.Split('.').Select(uint.Parse).ToArray();
                if (type == 0xA0)
                {
                    var hit = data.FirstOrDefault(x => x.Text == oid);
                    vars.Add(hit.Text == null ? Bind(oid, 0x81, Array.Empty<byte>()) : Bind(oid, hit.Type, hit.Data));
                }
                else if (type == 0xA1)
                {
                    var one = data.SkipWhile(x => Compare(x.Oid, key) <= 0).Take(1).ToList();
                    if (one.Count == 0) { error = 2; vars.Add(Bind(oid, 0x05, Array.Empty<byte>())); } else vars.Add(Bind(one[0].Text, one[0].Type, one[0].Data));
                }
                else
                {
                    var some = data.SkipWhile(x => Compare(x.Oid, key) <= 0).Take(max).ToList();
                    vars.AddRange(some.Select(x => Bind(x.Text, x.Type, x.Data)));
                    if (some.Count < max) vars.Add(Bind(oid, 0x82, Array.Empty<byte>()));
                }
            }
            var pdu = Ber.Tlv(0xA2, Ber.Cat(Ber.Int(id), Ber.Int(error), Ber.Int(error == 0 ? 0 : 1), Ber.Tlv(0x30, Ber.Cat(vars.ToArray()))));
            var msg = Ber.Tlv(0x30, Ber.Cat(Ber.Int(version), Ber.Str(string.Join("@", community)), pdu));
            await _udp.SendAsync(msg, r.RemoteEndPoint);
        }
    }

    static byte[] Bind(string oid, byte type, byte[] data) => Ber.Tlv(0x30, Ber.Cat(Ber.Oid(oid), Ber.Tlv(type, data)));
    public void Dispose() => _udp.Dispose();
}

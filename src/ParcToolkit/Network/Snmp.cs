// Client SNMP v2c / v3 en lecture seule, repris de SwitchMap (ScanTool).
#nullable disable
#pragma warning disable SYSLIB0021, SYSLIB0022, CA5350, CA5351
// SwitchMap - moteur SNMP v2c / v3 (USM : MD5/SHA, DES/AES-128) en C# pur, sans dépendance.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ParcToolkit.Network
{
    class SnmpException : Exception { public SnmpException(string m) : base(m) { } }

    class SnmpNoSuchName : SnmpException { public SnmpNoSuchName() : base("Valeur inconnue de l'équipement") { } }

    class SnmpVar
    {
        public string Oid;
        public byte Type;
        public byte[] Data;

        public bool IsEnd { get { return Type == 0x80 || Type == 0x81 || Type == 0x82; } }

        public long AsLong()
        {
            if (Data == null || Data.Length == 0) return 0;
            if (Type == 0x02)
            {
                long v = (Data[0] & 0x80) != 0 ? -1 : 0;
                foreach (var b in Data) v = (v << 8) | b;
                return v;
            }
            ulong u = 0;
            foreach (var b in Data) u = (u << 8) | b;
            return (long)u;
        }

        public string AsString()
        {
            if (Data == null) return "";
            if (Type == 0x04)
            {
                // texte imprimable ? sinon hexa
                bool printable = Data.All(b => b >= 32 && b < 127 || b == 9 || b == 10 || b == 13 || b >= 0xC2);
                if (printable) return Encoding.UTF8.GetString(Data).TrimEnd('\0').Trim();
                return BitConverter.ToString(Data).Replace("-", ":");
            }
            if (Type == 0x40 && Data.Length == 4) return string.Join(".", Data.Select(b => b.ToString()));
            if (Type == 0x06) return Ber.DecodeOid(Data, 0, Data.Length);
            return AsLong().ToString();
        }

        /// Dernier(s) élément(s) de l'OID après la racine (ex. index)
        public string Suffix(string root) { return Oid.Length > root.Length ? Oid.Substring(root.Length + 1) : ""; }
    }

    static class Ber
    {
        public static byte[] Cat(params byte[][] parts)
        {
            var r = new byte[parts.Sum(p => p.Length)];
            int o = 0;
            foreach (var p in parts) { Buffer.BlockCopy(p, 0, r, o, p.Length); o += p.Length; }
            return r;
        }

        static byte[] Len(int n)
        {
            if (n < 128) return new[] { (byte)n };
            var l = new List<byte>();
            while (n > 0) { l.Insert(0, (byte)(n & 0xFF)); n >>= 8; }
            l.Insert(0, (byte)(0x80 | l.Count));
            return l.ToArray();
        }

        public static byte[] Tlv(byte tag, byte[] v)
        {
            var len = Len(v.Length);
            var r = new byte[1 + len.Length + v.Length];
            r[0] = tag;
            Buffer.BlockCopy(len, 0, r, 1, len.Length);
            Buffer.BlockCopy(v, 0, r, 1 + len.Length, v.Length);
            return r;
        }

        public static byte[] Int(long v)
        {
            var b = new List<byte>();
            while (true)
            {
                byte x = (byte)(v & 0xFF);
                b.Insert(0, x);
                v >>= 8;
                if ((v == 0 && (x & 0x80) == 0) || (v == -1 && (x & 0x80) != 0)) break;
            }
            return Tlv(0x02, b.ToArray());
        }

        public static byte[] Str(byte[] s) { return Tlv(0x04, s); }
        public static byte[] Str(string s) { return Tlv(0x04, Encoding.UTF8.GetBytes(s ?? "")); }
        public static readonly byte[] Null = { 0x05, 0x00 };

        public static byte[] Oid(string oid)
        {
            var p = oid.Trim('.').Split('.').Select(x => uint.Parse(x)).ToArray();
            var b = new List<byte>();
            Base128(b, p[0] * 40 + (p.Length > 1 ? p[1] : 0));
            for (int i = 2; i < p.Length; i++) Base128(b, p[i]);
            return Tlv(0x06, b.ToArray());
        }

        static void Base128(List<byte> b, uint v)
        {
            var tmp = new List<byte> { (byte)(v & 0x7F) };
            v >>= 7;
            while (v > 0) { tmp.Insert(0, (byte)(0x80 | (v & 0x7F))); v >>= 7; }
            b.AddRange(tmp);
        }

        public static string DecodeOid(byte[] d, int s, int l)
        {
            var parts = new List<ulong>();
            ulong cur = 0;
            for (int i = s; i < s + l; i++)
            {
                cur = (cur << 7) | (uint)(d[i] & 0x7F);
                if ((d[i] & 0x80) == 0) { parts.Add(cur); cur = 0; }
            }
            if (parts.Count == 0) return "";
            var sb = new StringBuilder();
            ulong f = parts[0];
            if (f < 40) sb.Append("0." + f);
            else if (f < 80) sb.Append("1." + (f - 40));
            else sb.Append("2." + (f - 80));
            for (int i = 1; i < parts.Count; i++) sb.Append('.').Append(parts[i]);
            return sb.ToString();
        }

        /// Lit un TLV à la position pos. Retourne le tag, le début et la longueur du contenu ; pos avance après le TLV.
        public static byte Read(byte[] d, ref int pos, out int start, out int len)
        {
            if (pos + 2 > d.Length) throw new SnmpException("Réponse SNMP tronquée");
            byte tag = d[pos++];
            int l = d[pos++];
            if ((l & 0x80) != 0)
            {
                int n = l & 0x7F; l = 0;
                if (n > 4) throw new SnmpException("Longueur BER invalide");
                for (int i = 0; i < n; i++) l = (l << 8) | d[pos++];
            }
            start = pos; len = l;
            if (start + len > d.Length) throw new SnmpException("Réponse SNMP tronquée");
            pos = start + len;
            return tag;
        }

        /// Entre dans un conteneur (SEQUENCE, PDU, ...) : pos se place au début de son contenu.
        public static byte Enter(byte[] d, ref int pos, out int end)
        {
            int s, l; byte t = Read(d, ref pos, out s, out l);
            pos = s; end = s + l;
            return t;
        }

        public static long ReadInt(byte[] d, ref int pos)
        {
            int s, l; Read(d, ref pos, out s, out l);
            long v = (l > 0 && (d[s] & 0x80) != 0) ? -1 : 0;
            for (int i = s; i < s + l; i++) v = (v << 8) | d[i];
            return v;
        }

        public static byte[] ReadBytes(byte[] d, ref int pos)
        {
            int s, l; Read(d, ref pos, out s, out l);
            var r = new byte[l]; Buffer.BlockCopy(d, s, r, 0, l); return r;
        }
    }

    class SnmpCreds
    {
        public string Host = "";
        public int Port = 161;
        public int Version = 2;              // 2 = v2c, 3 = v3
        public string Community = "public";
        public string User = "", AuthProto = "SHA", AuthPass = "", PrivProto = "AES", PrivPass = "";
        public int TimeoutMs = 2000, Retries = 1;
    }

    class SnmpClient : IDisposable
    {
        readonly SnmpCreds c;
        readonly UdpClient udp;
        readonly IPEndPoint ep;
        readonly Random rnd = new Random();
        int reqId, msgId;

        // état SNMPv3
        byte[] engineId;
        int engineBoots, engineTime;
        DateTime engineTimeAt;
        byte[] authKey, privKey;
        ulong aesSalt;
        uint desSalt;

        public const string UsmNotInTime = "1.3.6.1.6.3.15.1.1.2.0";

        public SnmpClient(SnmpCreds creds)
        {
            c = creds;
            IPAddress ip;
            if (!IPAddress.TryParse(c.Host.Trim(), out ip))
            {
                try { ip = Dns.GetHostAddresses(c.Host.Trim()).First(a => a.AddressFamily == AddressFamily.InterNetwork); }
                catch { throw new SnmpException("Nom ou adresse introuvable : " + c.Host); }
            }
            ep = new IPEndPoint(ip, c.Port);
            udp = new UdpClient(ip.AddressFamily);
            try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { } // SIO_UDP_CONNRESET (Windows)
            reqId = rnd.Next(1000, int.MaxValue / 2);
            msgId = rnd.Next(1000, int.MaxValue / 2);
            aesSalt = ((ulong)(uint)rnd.Next() << 32) | (uint)rnd.Next();
            desSalt = (uint)rnd.Next();
        }

        public void Dispose() { try { udp.Close(); } catch { } }

        // ------------------------------------------------------------ API
        public List<SnmpVar> Get(params string[] oids) { return Request(0xA0, oids, 0, 0, 0); }

        /// Parcourt une branche (GetBulk). vlan > 0 : contexte VLAN Cisco (community@vlan en v2c, contexte "vlan-N" en v3).
        public List<SnmpVar> Walk(string root, int vlan = 0, int maxRep = 25)
        {
            var res = new List<SnmpVar>();
            if (c.Version == 1)
            {
                // SNMP v1 : pas de GetBulk, et la fin de l'arbre arrive comme une erreur « noSuchName ».
                for (string at = root; res.Count < 5000;)
                {
                    List<SnmpVar> one;
                    try { one = Request(0xA1, new[] { at }, 0, 0, vlan); }
                    catch (SnmpNoSuchName) { return res; }
                    if (one.Count == 0 || one[0].IsEnd || one[0].Oid == at || !one[0].Oid.StartsWith(root + ".")) return res;
                    res.Add(one[0]); at = one[0].Oid;
                }
                return res;
            }
            string cur = root;
            string prefix = root + ".";
            for (int guard = 0; guard < 20000; guard++)
            {
                var vars = Request(0xA5, new[] { cur }, 0, maxRep, vlan);
                if (vars.Count == 0) break;
                foreach (var v in vars)
                {
                    if (v.IsEnd || !v.Oid.StartsWith(prefix)) return res;
                    if (v.Oid == cur) return res; // pas de progression
                    res.Add(v);
                    cur = v.Oid;
                }
            }
            return res;
        }

        // ------------------------------------------------------------ cœur
        List<SnmpVar> Request(byte pduType, string[] oids, int a, int b, int vlan)
        {
            if (c.Version == 3) return RequestV3(pduType, oids, a, b, vlan, 0);

            string community = vlan > 0 ? c.Community + "@" + vlan : c.Community;
            for (int attempt = 0; attempt <= c.Retries; attempt++)
            {
                int id = ++reqId;
                var msg = Ber.Tlv(0x30, Ber.Cat(Ber.Int(c.Version == 1 ? 0 : 1), Ber.Str(community), Pdu(pduType, id, a, b, oids)));
                var resp = SendReceive(msg, data =>
                {
                    int pos = 0, end;
                    Ber.Enter(data, ref pos, out end);
                    Ber.ReadInt(data, ref pos);                // version
                    Ber.ReadBytes(data, ref pos);              // community
                    return pos;
                }, id, false);
                if (resp != null) return resp;
            }
            throw new SnmpException(vlan > 0
                ? "Pas de réponse pour le VLAN " + vlan
                : "Pas de réponse SNMP de " + c.Host + " (IP, community, ACL SNMP ou pare-feu ?)");
        }

        static byte[] Pdu(byte type, int id, int a, int b, string[] oids)
        {
            var vbs = oids.Select(o => Ber.Tlv(0x30, Ber.Cat(Ber.Oid(o), Ber.Null))).ToArray();
            return Ber.Tlv(type, Ber.Cat(Ber.Int(id), Ber.Int(a), Ber.Int(b), Ber.Tlv(0x30, Ber.Cat(vbs))));
        }

        /// Envoie et attend la réponse correspondante. headerParser renvoie la position du PDU.
        List<SnmpVar> SendReceive(byte[] msg, Func<byte[], int> headerParser, int expectedId, bool v3)
        {
            udp.Send(msg, msg.Length, ep);
            var deadline = DateTime.Now.AddMilliseconds(c.TimeoutMs);
            while (true)
            {
                int remaining = (int)(deadline - DateTime.Now).TotalMilliseconds;
                if (remaining <= 0) return null;
                udp.Client.ReceiveTimeout = Math.Max(remaining, 1);
                byte[] data;
                try { IPEndPoint from = null; data = udp.Receive(ref from); }
                catch (SocketException) { return null; }
                try
                {
                    int pos = headerParser(data);
                    if (pos < 0) continue;
                    int rid, err, errIdx; byte ptype;
                    var vars = ParsePdu(data, pos, out ptype, out rid, out err, out errIdx);
                    if (rid != expectedId) continue;
                    if (err == 2) throw new SnmpNoSuchName();
                    if (err != 0) throw new SnmpException("Erreur SNMP : " + ErrName(err));
                    return vars;
                }
                catch (SnmpException) { throw; }
                catch { continue; }
            }
        }

        static string ErrName(int e)
        {
            switch (e)
            {
                case 1: return "réponse trop grande";
                case 2: return "OID inconnu";
                case 5: return "erreur générale";
                case 6: return "accès refusé (noAccess)";
                case 16: return "autorisation refusée (vue SNMP ?)";
                default: return "code " + e;
            }
        }

        static List<SnmpVar> ParsePdu(byte[] d, int pos, out byte type, out int id, out int err, out int errIdx)
        {
            int end;
            type = Ber.Enter(d, ref pos, out end);
            id = (int)Ber.ReadInt(d, ref pos);
            err = (int)Ber.ReadInt(d, ref pos);
            errIdx = (int)Ber.ReadInt(d, ref pos);
            int vlEnd;
            Ber.Enter(d, ref pos, out vlEnd);
            var list = new List<SnmpVar>();
            while (pos < vlEnd)
            {
                int vbEnd;
                Ber.Enter(d, ref pos, out vbEnd);
                int s, l;
                Ber.Read(d, ref pos, out s, out l);
                string oid = Ber.DecodeOid(d, s, l);
                byte t = Ber.Read(d, ref pos, out s, out l);
                var data = new byte[l]; Buffer.BlockCopy(d, s, data, 0, l);
                list.Add(new SnmpVar { Oid = oid, Type = t, Data = data });
                pos = vbEnd;
            }
            return list;
        }

        // ------------------------------------------------------------ SNMPv3 / USM
        bool UseAuth { get { return !string.IsNullOrEmpty(c.AuthProto) && c.AuthProto != "Aucune" && c.AuthPass.Length > 0; } }
        bool UsePriv { get { return UseAuth && !string.IsNullOrEmpty(c.PrivProto) && c.PrivProto != "Aucun" && c.PrivPass.Length > 0; } }
        bool Sha { get { return c.AuthProto.ToUpperInvariant().StartsWith("SHA"); } }
        bool Aes { get { return c.PrivProto.ToUpperInvariant().StartsWith("AES"); } }

        void Discover()
        {
            for (int attempt = 0; attempt <= c.Retries; attempt++)
            {
                int mid = ++msgId, rid = ++reqId;
                var sec = Ber.Tlv(0x30, Ber.Cat(Ber.Str(new byte[0]), Ber.Int(0), Ber.Int(0), Ber.Str(new byte[0]), Ber.Str(new byte[0]), Ber.Str(new byte[0])));
                var scoped = Ber.Tlv(0x30, Ber.Cat(Ber.Str(new byte[0]), Ber.Str(new byte[0]), Pdu(0xA0, rid, 0, 0, new string[0])));
                var hdr = Ber.Tlv(0x30, Ber.Cat(Ber.Int(mid), Ber.Int(65507), Ber.Str(new byte[] { 0x04 }), Ber.Int(3)));
                var msg = Ber.Tlv(0x30, Ber.Cat(Ber.Int(3), hdr, Ber.Str(sec), scoped));
                udp.Send(msg, msg.Length, ep);
                var deadline = DateTime.Now.AddMilliseconds(c.TimeoutMs);
                while (DateTime.Now < deadline)
                {
                    udp.Client.ReceiveTimeout = Math.Max(1, (int)(deadline - DateTime.Now).TotalMilliseconds);
                    byte[] data;
                    try { IPEndPoint from = null; data = udp.Receive(ref from); }
                    catch (SocketException) { break; }
                    try
                    {
                        var h = ParseV3Header(data);
                        if (h.MsgId != mid || h.EngineId.Length == 0) continue;
                        engineId = h.EngineId; engineBoots = h.Boots; engineTime = h.Time; engineTimeAt = DateTime.Now;
                        if (UseAuth)
                        {
                            authKey = LocalizeKey(c.AuthPass, engineId, Sha);
                            if (UsePriv) privKey = LocalizeKey(c.PrivPass, engineId, Sha);
                        }
                        return;
                    }
                    catch { }
                }
            }
            throw new SnmpException("Pas de réponse SNMPv3 de " + c.Host + " (IP, ACL SNMP ou pare-feu ?)");
        }

        class V3Header
        {
            public int MsgId, Boots, Time, Flags, PduPos;
            public byte[] EngineId, User, AuthParams, PrivParams;
            public byte[] Data;
        }

        static V3Header ParseV3Header(byte[] d)
        {
            var h = new V3Header { Data = d };
            int pos = 0, end;
            Ber.Enter(d, ref pos, out end);
            if (Ber.ReadInt(d, ref pos) != 3) throw new SnmpException("version");
            int hEnd;
            Ber.Enter(d, ref pos, out hEnd);
            h.MsgId = (int)Ber.ReadInt(d, ref pos);
            Ber.ReadInt(d, ref pos);
            var fl = Ber.ReadBytes(d, ref pos);
            h.Flags = fl.Length > 0 ? fl[0] : 0;
            pos = hEnd;
            var sp = Ber.ReadBytes(d, ref pos);
            int p2 = 0, e2;
            Ber.Enter(sp, ref p2, out e2);
            h.EngineId = Ber.ReadBytes(sp, ref p2);
            h.Boots = (int)Ber.ReadInt(sp, ref p2);
            h.Time = (int)Ber.ReadInt(sp, ref p2);
            h.User = Ber.ReadBytes(sp, ref p2);
            h.AuthParams = Ber.ReadBytes(sp, ref p2);
            h.PrivParams = Ber.ReadBytes(sp, ref p2);
            h.PduPos = pos; // scopedPDU (en clair ou chiffré)
            return h;
        }

        List<SnmpVar> RequestV3(byte pduType, string[] oids, int a, int b, int vlan, int depth)
        {
            if (engineId == null) Discover();
            string ctx = vlan > 0 ? "vlan-" + vlan : "";
            for (int attempt = 0; attempt <= c.Retries; attempt++)
            {
                int mid = ++msgId, rid = ++reqId;
                var msg = BuildV3(Pdu(pduType, rid, a, b, oids), ctx, mid);
                udp.Send(msg, msg.Length, ep);
                var deadline = DateTime.Now.AddMilliseconds(c.TimeoutMs);
                while (DateTime.Now < deadline)
                {
                    udp.Client.ReceiveTimeout = Math.Max(1, (int)(deadline - DateTime.Now).TotalMilliseconds);
                    byte[] data;
                    try { IPEndPoint from = null; data = udp.Receive(ref from); }
                    catch (SocketException) { break; }
                    V3Header h;
                    byte[] scoped;
                    try
                    {
                        h = ParseV3Header(data);
                        if (h.MsgId != mid) continue;
                        int pos = h.PduPos;
                        if ((h.Flags & 0x02) != 0)
                        {
                            var enc = Ber.ReadBytes(data, ref pos);
                            scoped = Decrypt(enc, h);
                        }
                        else
                        {
                            int s, l; Ber.Read(data, ref pos, out s, out l);
                            scoped = new byte[pos - h.PduPos]; Buffer.BlockCopy(data, h.PduPos, scoped, 0, scoped.Length);
                        }
                    }
                    catch { continue; }

                    int sp = 0, se;
                    Ber.Enter(scoped, ref sp, out se);
                    Ber.ReadBytes(scoped, ref sp);   // contextEngineID
                    Ber.ReadBytes(scoped, ref sp);   // contextName
                    byte ptype; int id, err, errIdx;
                    var vars = ParsePdu(scoped, sp, out ptype, out id, out err, out errIdx);
                    if (ptype == 0xA8) // Report
                    {
                        string roid = vars.Count > 0 ? vars[0].Oid : "";
                        if (roid == UsmNotInTime && depth < 2)
                        {
                            engineBoots = h.Boots; engineTime = h.Time; engineTimeAt = DateTime.Now;
                            return RequestV3(pduType, oids, a, b, vlan, depth + 1);
                        }
                        throw new SnmpException(ReportText(roid, ctx));
                    }
                    if (err != 0) throw new SnmpException("Erreur SNMP : " + ErrName(err));
                    return vars;
                }
            }
            throw new SnmpException(vlan > 0 ? "Pas de réponse pour le contexte " + ctx : "Pas de réponse SNMPv3 de " + c.Host);
        }

        static string ReportText(string oid, string ctx)
        {
            switch (oid)
            {
                case "1.3.6.1.6.3.15.1.1.1.0": return "SNMPv3 : niveau de sécurité non supporté (auth/priv du groupe ?)";
                case "1.3.6.1.6.3.15.1.1.3.0": return "SNMPv3 : utilisateur inconnu";
                case "1.3.6.1.6.3.15.1.1.4.0": return "SNMPv3 : engineID inconnu";
                case "1.3.6.1.6.3.15.1.1.5.0": return "SNMPv3 : mot de passe d'authentification incorrect (ou mauvais algorithme MD5/SHA)";
                case "1.3.6.1.6.3.15.1.1.6.0": return "SNMPv3 : erreur de déchiffrement (mot de passe de chiffrement ou algorithme DES/AES incorrect)";
                case "1.3.6.1.6.3.12.1.5.0": return "SNMPv3 : contexte « " + ctx + " » inconnu (ajoutez « context vlan- match prefix » au groupe SNMP)";
                case "1.3.6.1.6.3.12.1.4.0": return "SNMPv3 : contexte « " + ctx + " » non autorisé";
                default: return "SNMPv3 : erreur " + oid;
            }
        }

        byte[] BuildV3(byte[] pdu, string ctx, int mid)
        {
            bool auth = UseAuth, priv = UsePriv;
            byte flags = (byte)((auth ? 1 : 0) | (priv ? 2 : 0) | 4);
            int boots = engineBoots;
            int time = engineTime + (int)(DateTime.Now - engineTimeAt).TotalSeconds;
            var scoped = Ber.Tlv(0x30, Ber.Cat(Ber.Str(engineId), Ber.Str(ctx), pdu));
            byte[] privParams = new byte[0];
            byte[] scopedField = scoped;
            if (priv)
            {
                if (Aes)
                {
                    var salt = BE64(aesSalt++);
                    var iv = Ber.Cat(BE32((uint)boots), BE32((uint)time), salt);
                    scopedField = Ber.Str(AesCfb(privKey.Take(16).ToArray(), iv, scoped, true));
                    privParams = salt;
                }
                else
                {
                    var salt = Ber.Cat(BE32((uint)boots), BE32(desSalt++));
                    var preIv = privKey.Skip(8).Take(8).ToArray();
                    var iv = new byte[8];
                    for (int i = 0; i < 8; i++) iv[i] = (byte)(preIv[i] ^ salt[i]);
                    int padded = (scoped.Length + 7) / 8 * 8;
                    var buf = new byte[padded]; Buffer.BlockCopy(scoped, 0, buf, 0, scoped.Length);
                    scopedField = Ber.Str(DesCbc(privKey.Take(8).ToArray(), iv, buf, true));
                    privParams = salt;
                }
            }
            var secEngine = Ber.Str(engineId);
            var secBoots = Ber.Int(boots);
            var secTime = Ber.Int(time);
            var secUser = Ber.Str(c.User);
            var secAuth = Ber.Str(auth ? new byte[12] : new byte[0]);
            var secPriv = Ber.Str(privParams);
            var secContent = Ber.Cat(secEngine, secBoots, secTime, secUser, secAuth, secPriv);
            var secSeq = Ber.Tlv(0x30, secContent);
            var secOctet = Ber.Str(secSeq);
            var ver = Ber.Int(3);
            var hdr = Ber.Tlv(0x30, Ber.Cat(Ber.Int(mid), Ber.Int(65507), Ber.Str(new[] { flags }), Ber.Int(3)));
            var body = Ber.Cat(ver, hdr, secOctet, scopedField);
            var msg = Ber.Tlv(0x30, body);
            if (auth)
            {
                int off = (msg.Length - body.Length) + ver.Length + hdr.Length
                          + (secOctet.Length - secSeq.Length) + (secSeq.Length - secContent.Length)
                          + secEngine.Length + secBoots.Length + secTime.Length + secUser.Length + 2;
                byte[] mac;
                using (HMAC h = Sha ? (HMAC)new HMACSHA1(authKey) : new HMACMD5(authKey)) mac = h.ComputeHash(msg);
                Buffer.BlockCopy(mac, 0, msg, off, 12);
            }
            return msg;
        }

        byte[] Decrypt(byte[] enc, V3Header h)
        {
            if (privKey == null) throw new SnmpException("Réponse chiffrée mais aucun mot de passe de chiffrement");
            if (Aes)
            {
                var iv = Ber.Cat(BE32((uint)h.Boots), BE32((uint)h.Time), h.PrivParams);
                return AesCfb(privKey.Take(16).ToArray(), iv, enc, false);
            }
            var preIv = privKey.Skip(8).Take(8).ToArray();
            var iv2 = new byte[8];
            for (int i = 0; i < 8; i++) iv2[i] = (byte)(preIv[i] ^ h.PrivParams[i]);
            int n = enc.Length / 8 * 8;
            return DesCbc(privKey.Take(8).ToArray(), iv2, enc.Take(n).ToArray(), false);
        }

        // ------------------------------------------------------------ crypto
        public static byte[] LocalizeKey(string password, byte[] engineId, bool sha)
        {
            using (HashAlgorithm h = sha ? (HashAlgorithm)SHA1.Create() : MD5.Create())
            {
                var pw = Encoding.UTF8.GetBytes(password);
                var buf = new byte[1048576];
                for (int i = 0; i < buf.Length; i++) buf[i] = pw[i % pw.Length];
                var ku = h.ComputeHash(buf);
                return h.ComputeHash(Ber.Cat(ku, engineId, ku));
            }
        }

        static byte[] AesCfb(byte[] key, byte[] iv, byte[] data, bool encrypt)
        {
            using (var aes = System.Security.Cryptography.Aes.Create())
            {
                aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
                using var ecb = aes.CreateEncryptor();
                var output = new byte[data.Length];
                var reg = (byte[])iv.Clone();
                var ks = new byte[16];
                for (int off = 0; off < data.Length; off += 16)
                {
                    ecb.TransformBlock(reg, 0, 16, ks, 0);
                    int n = Math.Min(16, data.Length - off);
                    for (int i = 0; i < n; i++) output[off + i] = (byte)(data[off + i] ^ ks[i]);
                    if (n == 16) Buffer.BlockCopy(encrypt ? output : data, off, reg, 0, 16);
                }
                return output;
            }
        }

        static byte[] DesCbc(byte[] key, byte[] iv, byte[] data, bool encrypt)
        {
            using (var des = new DESCryptoServiceProvider { Mode = CipherMode.CBC, Padding = PaddingMode.None, Key = key, IV = iv })
            using (var t = encrypt ? des.CreateEncryptor() : des.CreateDecryptor())
                return t.TransformFinalBlock(data, 0, data.Length);
        }

        static byte[] BE32(uint v) { return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }
        static byte[] BE64(ulong v) { return Ber.Cat(BE32((uint)(v >> 32)), BE32((uint)v)); }
    }
}

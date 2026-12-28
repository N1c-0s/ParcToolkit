using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace ParcToolkit.Services;

public sealed class ReportOptions
{
    public string Title { get; set; } = "Rapport du parc informatique";
    public bool Summary { get; set; } = true;
    public bool Watch { get; set; } = true;
    public bool Computers { get; set; } = true;
    public bool Printers { get; set; } = true;
    public bool Network { get; set; } = true;
    public bool Servers { get; set; } = true;
    public bool Actions { get; set; }
    /// <summary>Noms des utilisateurs dans les tableaux.</summary>
    public bool Users { get; set; } = true;
}

/// <summary>Rapport HTML autonome, prêt à imprimer ou à enregistrer en PDF depuis le navigateur.</summary>
public static class ReportBuilder
{
    static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

    static void Table(StringBuilder b, string[] head, IEnumerable<string[]> rows)
    {
        b.Append("<table><thead><tr>").Append(string.Concat(head.Select(h => $"<th>{E(h)}</th>"))).Append("</tr></thead><tbody>");
        foreach (var r in rows) b.Append("<tr>").Append(string.Concat(r.Select(c => $"<td>{E(c)}</td>"))).Append("</tr>");
        b.Append("</tbody></table>");
    }

    public static string Build(Store s, ReportOptions o)
    {
        var all = s.Postes.ToList();
        var inv = all.Where(p => p.Inventory != null).ToList();
        var b = new StringBuilder();
        b.Append("<!DOCTYPE html><html lang=\"fr\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>").Append(E(o.Title)).Append("""
            </title><style>
            body{font:14px/1.45 "Segoe UI",system-ui,sans-serif;color:#1b1b1b;background:#fff;max-width:1100px;margin:32px auto;padding:0 24px}
            h1{font-size:26px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 10px;break-after:avoid}.soft{color:#5c5c5c}
            .kpi{display:grid;grid-template-columns:repeat(auto-fit,minmax(160px,1fr));gap:12px;margin-top:20px}.kpi div{border:1px solid #d9d9d9;border-radius:8px;padding:12px 14px}.kpi b{display:block;font-size:24px}
            table{width:100%;border-collapse:collapse;font-size:12.5px}th{text-align:left;color:#5c5c5c;font-weight:600;border-bottom:2px solid #c9c9c9;padding:6px 8px}td{border-bottom:1px solid #e6e6e6;padding:5px 8px;vertical-align:top;overflow-wrap:anywhere}
            thead{display:table-header-group}tr{break-inside:avoid}@media print{body{margin:0;max-width:none;padding:0}@page{margin:14mm}}
            </style></head><body>
            """);
        b.Append($"<h1>{E(o.Title)}</h1><p class=\"soft\">{DateTime.Now:dd/MM/yyyy HH:mm}, établi par {E(s.Settings.Technician)}. {all.Count} postes connus, dont {inv.Count} inventoriés. Les chiffres portent sur les postes inventoriés.</p>");

        if (o.Summary)
        {
            void Kpi(string label, object v) => b.Append($"<div><b>{E(v.ToString())}</b>{E(label)}</div>");
            b.Append("<div class=\"kpi\">");
            Kpi("postes inventoriés", inv.Count);
            Kpi("avec un point à voir", inv.Count(p => p.DailyAlerts.Count > 0));
            Kpi("redémarrage en attente", inv.Count(p => p.Inventory!.RebootPending));
            Kpi("postes avec des mises à jour Windows à faire", all.Count(p => p.PendingUpdates > 0));
            Kpi("imprimantes", s.Network.Devices.Count(d => d.IsPrinter));
            Kpi("autres appareils réseau", s.Network.Devices.Count(d => !d.IsPrinter && d.Type != "Windows"));
            b.Append("</div><h2>Systèmes</h2>");
            Table(b, new[] { "Windows", "Postes" }, inv.GroupBy(p => p.OsText).OrderByDescending(g => g.Count()).Select(g => new[] { g.Key, g.Count().ToString() }));
            var office = inv.Where(p => p.Inventory!.Office.Length > 0).GroupBy(p => p.Inventory!.Office).OrderByDescending(g => g.Count()).ToList();
            if (office.Count > 0) { b.Append("<h2>Office</h2>"); Table(b, new[] { "Produit", "Postes" }, office.Select(g => new[] { g.Key, g.Count().ToString() })); }
        }
        if (o.Watch)
        {
            var l = inv.Where(p => p.DailyAlerts.Count > 0).OrderBy(p => p.DailyAlerts.Any(a => a.Kind == "error") ? 0 : 1).ThenBy(p => p.Name).ToList();
            b.Append($"<h2>Postes à voir ({l.Count})</h2>");
            if (l.Count == 0) b.Append("<p>Rien à signaler sur les postes inventoriés.</p>");
            else Table(b, new[] { "Poste", o.Users ? "Utilisateur" : "Service", "À voir", "Lu le" }, l.Select(p => new[] { p.Name, o.Users ? p.User : p.Ou, p.DailyText, p.Inventory!.Date }));
        }
        var servers = all.Where(p => p.Server != null).OrderBy(p => p.Name).ToList();
        if (o.Servers && servers.Count > 0)
        {
            b.Append($"<h2>Serveurs ({servers.Count})</h2>");
            Table(b, new[] { "Serveur", "Rôles", "Place libre", "À voir", "Lu le" }, servers.Select(p => new[] { p.Name, p.ServerRoles, p.ServerDisks, p.ServerTodo, p.ServerRead }));
            var vms = servers.SelectMany(p => p.Server!.Vms.Select(v => new[] { v.Name, p.Name, v.StateText, $"{v.MemoryGB:0.#} Go", $"{v.DiskGB:0} Go", v.CheckpointText })).ToList();
            if (vms.Count > 0) { b.Append($"<h2>Machines virtuelles ({vms.Count})</h2>"); Table(b, new[] { "Machine", "Hôte", "État", "Mémoire", "Disques", "Points de contrôle" }, vms); }
            var copies = servers.SelectMany(p => p.Server!.Copies.Select(c => new[] { c.Name, p.Name, c.Enabled ? c.ResultText : "Désactivée", c.LastRun, c.ModeText })).ToList();
            if (copies.Count > 0) { b.Append("<h2>Copies planifiées</h2>"); Table(b, new[] { "Tâche", "Serveur", "Résultat", "Dernière", "Mode" }, copies); }
        }
        if (o.Servers && s.Nas.Any(n => n.Status != null))
        {
            b.Append("<h2>NAS</h2>");
            Table(b, new[] { "NAS", "Volume", "Libre", "Taille", "Rempli", "État", "Lu le" }, s.Nas.Where(n => n.Status != null).SelectMany(n => n.Status!.Volumes.Select(v => new[] { n.Status.Label(n.Host), v.Name, v.FreeText, v.TotalText, v.PercentText, v.Status, n.Status.Read.ToString("dd/MM/yyyy HH:mm") })));
        }
        if (o.Computers && inv.Count > 0)
        {
            b.Append($"<h2>Postes ({inv.Count})</h2>");
            Table(b, new[] { "Poste", o.Users ? "Utilisateur" : "Service", "Modèle", "N° de série", "Windows", "RAM", "C: libre", "BitLocker", "Mises à jour" }, inv.OrderBy(p => p.Name).Select(p =>
            {
                var i = p.Inventory!; var c = i.Disks.FirstOrDefault(d => d.Letter == "C:");
                return new[] { p.Name, o.Users ? p.User : p.Ou, $"{i.Manufacturer} {i.Model}", i.Serial, p.OsText, $"{i.RamGB:0} Go", c == null ? "" : $"{c.FreeGB:0} / {c.SizeGB:0} Go", i.BitLocker, p.PendingUpdates?.ToString() ?? "non cherché" };
            }));
        }
        if (o.Printers && s.Network.Devices.Any(d => d.IsPrinter))
        {
            b.Append("<h2>Imprimantes</h2>");
            Table(b, new[] { "Imprimante", "Adresse", "Modèle", "N° de série", "Emplacement", "Compteur", "Encres", "État" }, s.Network.Devices.Where(d => d.IsPrinter).OrderBy(d => d.Label).Select(d => new[] { d.Label, d.Ip, d.ModelText, d.Printer?.Serial ?? "", d.PlaceText, d.PagesText, string.Join(", ", d.Inks.Select(i => $"{(i.Color.Length > 0 ? i.Color : i.Name)} {i.Text}")), d.PrinterState }));
        }
        if (o.Network)
        {
            var dev = s.Network.Devices.Where(d => !d.IsPrinter && d.Type is not ("Windows" or "Inconnu" or "")).GroupBy(d => d.Type).OrderByDescending(g => g.Count()).ToList();
            if (dev.Count > 0) { b.Append("<h2>Autres appareils</h2>"); Table(b, new[] { "Type", "Nombre", "Fabricants" }, dev.Select(g => new[] { g.Key, g.Count().ToString(), string.Join(", ", g.Select(d => d.Vendor).Where(v => v.Length > 0).Distinct().Take(6)) })); }
        }
        if (o.Actions)
        {
            var since = DateTime.Now.AddDays(-30);
            var l = s.Journal.Where(j => j.Time >= since).ToList();
            b.Append($"<h2>Interventions des 30 derniers jours ({l.Count})</h2>");
            Table(b, new[] { "Date", "Poste", "Action", "Résultat", "Technicien" }, l.Take(500).Select(j => new[] { j.TimeText, j.Computer, j.Action, j.Status, j.Technician }));
            if (l.Count > 500) b.Append("<p class=\"soft\">Les 500 plus récentes sont affichées.</p>");
        }
        return b.Append("</body></html>").ToString();
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ParcToolkit.Services;

/// <summary>Utilisateur lu dans l'annuaire ; gardé en mémoire seulement, jamais écrit sur le disque.</summary>
public sealed class AdUser
{
    public string Dn { get; set; } = "";
    public string Login { get; set; } = "";
    public string Name { get; set; } = "";
    public string Mail { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Department { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Ou { get; set; } = "";
    public bool Disabled { get; set; }
    public bool NeverExpires { get; set; }
    public bool Locked { get; set; }
    public bool PasswordExpired { get; set; }
    public bool MustChange { get; set; }
    public bool Admin { get; set; }
    public string PasswordSet { get; set; } = "";
    public string PasswordExpires { get; set; } = "";
    public string LastLogon { get; set; } = "";
    public string AccountExpires { get; set; } = "";
    public string LockedAt { get; set; } = "";
    public List<string> Groups { get; set; } = new();

    /// <summary>Postes où il est connecté, d'après la dernière lecture de chaque poste.</summary>
    public string Computers { get; set; } = "";

    static DateTime? Day(string s) => DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
    public int? DaysToExpire => !Disabled && !PasswordExpired && !MustChange && Day(PasswordExpires) is { } d && d > DateTime.Now ? (int)Math.Ceiling((d - DateTime.Now).TotalDays) : null;
    public bool Ended => Day(AccountExpires) is { } d && d < DateTime.Now;
    public bool Inactive => !Disabled && Day(LastLogon) is { } d && (DateTime.Now - d).TotalDays > 90;
    public string Service => Department.Length > 0 ? Department : Ou.Split(" < ")[0];

    // Mêmes noms que Poste : la liste reprend les cellules de la page Parc.
    public string Level => Disabled ? "off" : Locked || Ended ? "err" : PasswordExpired || MustChange || DaysToExpire <= 7 ? "warn" : "ok";
    public int LevelRank => Array.IndexOf(new[] { "err", "warn", "ok", "off" }, Level);
    public string StateText => Disabled ? "Désactivé" : Locked ? "Verrouillé" : Ended ? "Compte expiré" : PasswordExpired ? "Mot de passe expiré" : MustChange ? "Doit le changer" : DaysToExpire <= 7 ? $"Expire dans {DaysToExpire} j" : "Actif";
    public string SideText => Disabled ? "" : Admin ? "administrateur" : Inactive ? "inactif" : "";
    public string AlertText => Locked && LockedAt.Length > 0 ? "Verrouillé depuis le " + Dates.Fr(LockedAt) : MustChange ? "Doit changer son mot de passe à la prochaine ouverture de session" : StateText;
    public string LastLogonText => Dates.Fr(LastLogon);

    public bool Matches(string q) => q.Length == 0 || q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => new[] { Name, Login, Mail, Phone, Department, Title, Description, Ou, Computers }.Any(x => CultureInfo.InvariantCulture.CompareInfo.IndexOf(x, w, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0));

    /// <summary>Mot de passe temporaire facile à dicter, sans lettre ambiguë : « Mokira-4827-Vesuta » (environ 50 bits).</summary>
    public static string NewPassword()
    {
        const string c = "bdfgkmnprstvz", v = "aeiou";
        string Word() { var s = new StringBuilder(); for (var i = 0; i < 3; i++) s.Append(c[RandomNumberGenerator.GetInt32(c.Length)]).Append(v[RandomNumberGenerator.GetInt32(v.Length)]); s[0] = char.ToUpperInvariant(s[0]); return s.ToString(); }
        return $"{Word()}-{RandomNumberGenerator.GetInt32(1000, 10000)}-{Word()}";
    }
}

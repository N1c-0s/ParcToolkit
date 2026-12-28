using System.Collections.Generic;

namespace ParcToolkit.Services;

public sealed record InputDef(string Key, string Label, string Default);

public sealed class ActionDef
{
    public required string Group { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public required string Engine { get; init; }
    public Dictionary<string, object> Args { get; init; } = new();
    public InputDef[] Inputs { get; init; } = System.Array.Empty<InputDef>();
    /// <summary>Effet montré avant de lancer ; null = lecture seule, pas de confirmation.</summary>
    public string? Confirm { get; init; }
    public bool Danger { get; init; }
}

public static class Catalog
{
    public static readonly List<ActionDef> All = new()
    {
        new() { Group = "Diagnostic", Title = "Erreurs Windows des dernières 24 h", Description = "Journaux Système et Application, regroupées par cause.", Engine = "Show-RecentErrors" },
        new() { Group = "Diagnostic", Title = "Mesurer les fichiers temporaires", Description = "Espace récupérable, sans rien supprimer.", Engine = "Clear-TempFiles", Args = new() { ["Days"] = 7, ["Simulate"] = true } },

        new() { Group = "Réparation", Title = "Supprimer les fichiers temporaires", Description = "Windows\\Temp et dossiers Temp des utilisateurs, plus de 7 jours.", Engine = "Clear-TempFiles", Args = new() { ["Days"] = 7, ["Simulate"] = false },
            Confirm = "Suppression définitive des fichiers temporaires de plus de 7 jours, pour tous les utilisateurs du poste. Les fichiers en cours d'utilisation sont conservés." },
        new() { Group = "Réparation", Title = "Vider la file d'impression", Description = "Arrête le spouleur, supprime les travaux bloqués, redémarre.", Engine = "Clear-PrintQueue",
            Confirm = "Tous les documents en attente d'impression seront perdus et devront être relancés." },
        new() { Group = "Réparation", Title = "Réparer Windows (DISM + SFC)", Description = "Répare l'image puis les fichiers système. 10 à 45 minutes.", Engine = "Repair-WindowsFiles",
            Confirm = "Le poste peut être ralenti pendant 10 à 45 minutes. Pas de redémarrage automatique." },

        new() { Group = "Réseau et stratégies", Title = "Vider le cache DNS", Description = "Quand un nom pointe vers une ancienne adresse.", Engine = "Clear-DnsCache",
            Confirm = "Le cache DNS du poste sera vidé. Sans effet visible pour l'utilisateur." },
        new() { Group = "Réseau et stratégies", Title = "Actualiser les GPO", Description = "gpupdate /force, sans fermer la session.", Engine = "Update-GroupPolicy",
            Confirm = "Les stratégies de groupe seront réappliquées. Aucune fermeture de session." },

        new() { Group = "Utilisateur et redémarrage", Title = "Envoyer un message", Description = "Fenêtre affichée dans les sessions ouvertes.", Engine = "Send-UserMessage", Inputs = new[] { new InputDef("Text", "Message à afficher sur les postes", "") },
            Confirm = "Le message s'affichera devant l'utilisateur :\n« {Text} »" },
        new() { Group = "Utilisateur et redémarrage", Title = "Redémarrer", Description = "Avec délai et message d'avertissement.", Engine = "Restart-Poste", Danger = true,
            Inputs = new[] { new InputDef("Minutes", "Délai avant redémarrage, en minutes (1 à 1440)", "10"), new InputDef("Text", "Message affiché à l'utilisateur", "Le service informatique va redémarrer ce poste. Enregistrez votre travail.") },
            Confirm = "Redémarrage FORCÉ dans {Minutes} minute(s) : les documents non enregistrés seront perdus.\nMessage : « {Text} »" },
        new() { Group = "Utilisateur et redémarrage", Title = "Annuler le redémarrage prévu", Description = "Si un redémarrage a été programmé.", Engine = "Stop-PosteRestart",
            Confirm = "Le redémarrage programmé sera annulé." },
    };
}

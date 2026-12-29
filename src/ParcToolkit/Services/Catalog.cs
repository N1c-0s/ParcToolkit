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
    /// <summary>Un poste à la fois.</summary>
    public bool Single { get; init; }
    /// <summary>Action du moteur d'OfficeToolkit.</summary>
    public bool Office { get; init; }
    /// <summary>S'applique à un utilisateur du poste.</summary>
    public bool NeedsUser { get; init; }
}

public static class Catalog
{
    const string Backup = " Tout est sauvegardé d'abord : « Restaurer la dernière sauvegarde » annule l'opération.";
    const string Close = "Les applications Office ouvertes seront FERMÉES : ce qui n'est pas enregistré sera perdu.";

    /// <summary>Actions reprises d'OfficeToolkit.</summary>
    public static readonly List<ActionDef> Office = new()
    {
        new() { Office = true, NeedsUser = true, Group = "Office : diagnostic", Title = "Diagnostic Office", Description = "Version, doublons, profils Outlook, fichiers .ost et .pst, disque.", Engine = "Invoke-Diagnostic" },
        new() { Office = true, Group = "Office : diagnostic", Title = "Installations Office", Description = "Produits, version, canal, versions en double.", Engine = "Show-OfficeInstalls" },
        new() { Office = true, Group = "Office : diagnostic", Title = "État des licences", Description = "Licences en volume et produits installés.", Engine = "Show-LicenseStatus" },
        new() { Office = true, NeedsUser = true, Group = "Office : diagnostic", Title = "Fichiers de données Outlook", Description = "Emplacement et taille des .ost et .pst.", Engine = "Show-OutlookDataFiles" },
        new() { Office = true, NeedsUser = true, Group = "Office : diagnostic", Title = "Compléments Outlook", Description = "Compléments COM et leur état.", Engine = "Show-OutlookAddins" },
        new() { Office = true, NeedsUser = true, Group = "Office : diagnostic", Title = "Diagnostic WebDAV", Description = "WebClient, limite de taille, client Voltn, cache Office.", Engine = "Show-WebDavDiagnostic" },

        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Réinitialiser Outlook", Description = "Pour Outlook qui ne démarre plus. Le profil sera à recréer.", Engine = "Reset-OutlookConfig", Danger = true,
            Confirm = "Réinitialise la configuration Outlook de l'utilisateur. " + Close + "\nAu prochain lancement, il faudra recréer le profil Outlook." + Backup },
        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Nettoyer les identifiants Microsoft 365", Description = "Mot de passe redemandé en boucle.", Engine = "Clear-M365Identity", Danger = true,
            Confirm = "Efface le cache d'identité Microsoft 365 de l'utilisateur. " + Close + "\nIl devra se reconnecter à Office, Teams et OneDrive avec son mot de passe." + Backup },
        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Réinitialiser les licences", Description = "« Produit sans licence ».", Engine = "Reset-M365Licensing",
            Confirm = "Réinitialise l'état des licences de l'utilisateur, qui devra se reconnecter dans Word. " + Close + Backup },
        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Vider le cache Teams", Description = "Teams lent, statut figé, photos manquantes.", Engine = "Clear-TeamsCache",
            Confirm = "Teams sera fermé : un appel ou une réunion en cours sera COUPÉ." + Backup },
        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Vider le cache Office", Description = "Fichiers Voltn ou WebDAV bloqués ou en lecture seule.", Engine = "Clear-OfficeTempCache",
            Confirm = Close + "\nLes fichiers en attente d'envoi vers le serveur doivent être rouverts et enregistrés AVANT. Le cache principal est renommé, pas supprimé." },
        new() { Office = true, NeedsUser = true, Group = "Office : corrections", Title = "Régler le cache pour Voltn", Description = "2 jours de cache, suppression à la fermeture.", Engine = "Set-OfficeCachePolicy",
            Confirm = "Applique le réglage recommandé par Voltn à l'utilisateur. Effet au prochain lancement d'Office." },
        new() { Office = true, Group = "Office : corrections", Title = "Redémarrer WebClient", Description = "Lecteur WebDAV figé.", Engine = "Restart-WebClientService",
            Confirm = "Les lecteurs WebDAV seront coupés quelques secondes. " + Close },
        new() { Office = true, Group = "Office : corrections", Title = "Fichiers WebDAV jusqu'à 4 Go", Description = "Lève la limite Windows de 50 Mo.", Engine = "Set-WebDavSizeLimit",
            Confirm = "Le service WebClient sera redémarré : les lecteurs WebDAV seront coupés quelques secondes." },
        new() { Office = true, Group = "Office : corrections", Title = "Fermer les applications Office", Description = "Avant une intervention.", Engine = "Stop-OfficeApps", Danger = true, Confirm = Close },

        new() { Office = true, Group = "Office : installation", Title = "Mettre à jour Office", Description = "En arrière-plan.", Engine = "Start-OfficeUpdate", Confirm = Close },
        new() { Office = true, Group = "Office : installation", Title = "Réparation rapide", Description = "Hors ligne, quelques minutes.", Engine = "Start-OfficeRepair", Args = new() { ["Type"] = "QuickRepair" }, Confirm = Close },
        new() { Office = true, Single = true, Group = "Office : installation", Title = "Réparation en ligne", Description = "Réinstalle Office depuis Internet, 30 min à 1 h.", Engine = "Start-OfficeRepair", Args = new() { ["Type"] = "FullRepair" }, Danger = true,
            Confirm = "Office sera désinstallé puis réinstallé depuis Internet. L'utilisateur ne pourra pas s'en servir pendant 30 minutes à 1 heure. " + Close },
        new() { Office = true, Single = true, Group = "Office : installation", Title = "Simuler la désinstallation complète", Description = "Liste ce qui serait retiré, sans rien modifier.", Engine = "Remove-OfficeComplete", Args = new() { ["Simulation"] = true } },
        new() { Office = true, Single = true, Group = "Office : installation", Title = "Désinstaller complètement Office", Description = "Toutes les versions. Simulez d'abord.", Engine = "Remove-OfficeComplete", Args = new() { ["Simulation"] = false }, Danger = true,
            Confirm = "TOUTES les versions d'Office seront désinstallées et leurs restes supprimés. Cette opération ne s'annule pas : il faudra réinstaller Office.\nLes clés de produit en volume sont retirées. Les fichiers .pst, documents et signatures sont conservés." },
        new() { Office = true, Single = true, NeedsUser = true, Group = "Office : installation", Title = "Restaurer la dernière sauvegarde", Description = "Annule la dernière correction faite depuis ParcToolkit.", Engine = "Restore-LastBackup",
            Confirm = "Remet en place la configuration sauvegardée avant la dernière correction. " + Close },
    };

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

        new() { Group = "Réseau et stratégies", Title = "Autoriser le réveil par le réseau", Description = "Règle la carte réseau pour pouvoir allumer le PC à distance.", Engine = "Enable-WakeOnLan",
            Confirm = "La carte réseau filaire acceptera les réveils, et le démarrage rapide de Windows sera désactivé : le PC mettra quelques secondes de plus à démarrer. Pris en compte au prochain redémarrage. Le BIOS du PC doit aussi le permettre." },
        new() { Group = "Réseau et stratégies", Title = "Pas de mise en veille sur secteur", Description = "Le PC reste joignable tant qu'il est branché.", Engine = "Disable-Sleep",
            Confirm = "Le PC ne se mettra plus en veille quand il est branché : il consommera plus la nuit s'il n'est pas éteint. L'écran s'éteint toujours comme avant." },

        new() { Group = "Windows Update", Title = "Chercher les mises à jour", Description = "Compte ce qui manque sur chaque poste. 1 à 5 minutes.", Engine = "Get-WindowsUpdates" },
        new() { Group = "Windows Update", Title = "Installer les mises à jour", Description = "Tout ce qui est proposé, sauf les nouvelles versions de Windows.", Engine = "Install-WindowsUpdates", Args = new() { ["Ids"] = System.Array.Empty<string>() }, Danger = true,
            Confirm = "Toutes les mises à jour proposées seront téléchargées et installées. Cela peut dépasser une heure et ralentir le poste. Pas de redémarrage automatique : l'application vous dira où il est nécessaire." },

        new() { Group = "Utilisateur et redémarrage", Title = "Envoyer un message", Description = "Fenêtre affichée dans les sessions ouvertes.", Engine = "Send-UserMessage", Inputs = new[] { new InputDef("Text", "Message à afficher sur les postes", "") },
            Confirm = "Le message s'affichera devant l'utilisateur :\n« {Text} »" },
        new() { Group = "Utilisateur et redémarrage", Title = "Redémarrer", Description = "Avec délai et message d'avertissement.", Engine = "Restart-Poste", Danger = true,
            Inputs = new[] { new InputDef("Minutes", "Délai avant redémarrage, en minutes (1 à 1440)", "10"), new InputDef("Text", "Message affiché à l'utilisateur", "Le service informatique va redémarrer ce poste. Enregistrez votre travail.") },
            Confirm = "Redémarrage FORCÉ dans {Minutes} minute(s) : les documents non enregistrés seront perdus.\nMessage : « {Text} »" },
        new() { Group = "Utilisateur et redémarrage", Title = "Annuler le redémarrage prévu", Description = "Si un redémarrage a été programmé.", Engine = "Stop-PosteRestart",
            Confirm = "Le redémarrage programmé sera annulé." },
    };
}

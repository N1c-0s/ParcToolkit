using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;

namespace ParcToolkit.Services;

/// <summary>Une étape de préparation. Aucun mot de passe ici : AnyDesk utilise celui retenu, chiffré, dans les réglages.</summary>
public sealed class SetupStep
{
    /// <summary>software, anydesk, script ou action.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Installateur puis fichiers qui l'accompagnent.</summary>
    public List<string> Files { get; set; } = new();
    public string Arguments { get; set; } = "";
    /// <summary>Nom du script, ou clé de l'action.</summary>
    public string Key { get; set; } = "";

    [JsonIgnore] public string Title => Kind switch { "software" => "Installer " + Path.GetFileName(Files.FirstOrDefault() ?? "?"), "anydesk" => "Installer AnyDesk", "script" => $"Script « {Key} »", _ => SetupActions.Find(Key)?.Title ?? Key };
    [JsonIgnore] public string Detail => Kind switch
    {
        "software" => (Path.GetDirectoryName(Files.FirstOrDefault() ?? "") ?? "") + (Arguments.Length > 0 ? $", options : {Arguments}" : ""),
        "anydesk" => "Avec le fichier et le mot de passe retenus dans « Installer AnyDesk »",
        "script" => "Script de la page Scripts, dans sa version du moment",
        _ => SetupActions.Find(Key)?.Detail ?? "Action inconnue de cette version",
    };
}

public sealed class SetupProfile
{
    public string Name { get; set; } = "";
    public List<SetupStep> Steps { get; set; } = new();
}

public sealed record SetupAction(string Key, string Title, string Detail, string Engine);

public static class SetupActions
{
    public static readonly SetupAction[] All =
    {
        new("gpo", "Actualiser les GPO", "Applique tout de suite les stratégies du domaine", "Update-GroupPolicy"),
        new("veille", "Pas de mise en veille sur secteur", "Le PC reste joignable tant qu'il est branché", "Disable-Sleep"),
        new("reveil", "Autoriser le réveil par le réseau", "Règle la carte réseau et coupe le démarrage rapide de Windows", "Enable-WakeOnLan"),
        new("rdp", "Activer le Bureau à distance", "Réservé aux adresses d'administration des réglages", "Set-RemoteDesktop"),
        new("updates", "Installer les mises à jour Windows", "Peut dépasser une heure, sans redémarrage automatique", "Install-WindowsUpdates"),
        new("restart", "Redémarrer le PC", "Dans 2 minutes, avec un message. À mettre en dernier", "Restart-Poste"),
    };
    public static SetupAction? Find(string key) => All.FirstOrDefault(a => a.Key == key);

    public static List<SetupProfile> Examples() => new() { new() { Name = "Poste de base (exemple)", Steps = { Act("gpo"), Act("veille"), Act("reveil"), Act("updates") } } };
    public static SetupStep Act(string key) => new() { Kind = "action", Key = key };
}

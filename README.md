# Parc Toolkit

Application Windows pour gérer un parc de postes du domaine par WinRM, sans agent. Elle tourne seulement sur le poste d'administration.

![Fiche d'un poste, données fictives](https://raw.githubusercontent.com/N1c-0s/ParcToolkit/captures/03-fiche-pc.png)

![Page Parc, données fictives](https://raw.githubusercontent.com/N1c-0s/ParcToolkit/captures/01-parc.png)

## Première utilisation

1. Lancer `ParcToolkit.exe` avec un compte administrateur des postes (Maj + clic droit > Exécuter en tant qu'autre utilisateur). Rien à installer.
2. **Réglages** : vérifier les adresses d'administration. Ce PC doit avoir une adresse fixe.
3. **Parc** : ajouter un seul poste de test, le cocher, puis « Tester la connexion ».
4. S'il affiche « Prêt, par PsExec », WinRM est fermé : « Plus » > « Activer WinRM (PsExec) ». Puis « Inventorier », et double-clic pour ouvrir sa fiche.
5. Si tout va bien : « Charger l'Active Directory ».

`ParcToolkit.exe --demo` ouvre l'application avec un parc fictif, sans rien lancer.

L'exécutable n'est pas signé : SmartScreen peut demander « Informations complémentaires » > « Exécuter quand même ».

## Ce que fait la version 0.8.1

| Page | Contenu |
|---|---|
| Recherche | Un poste par nom, utilisateur, IP, MAC ou numéro de série ; sinon un appareil du réseau ou un port de switch |
| Parc | Active Directory, CSV ou saisie ; le plus urgent en premier ; état, inventaire, alertes ; actions sur les postes cochés ; export CSV |
| Relevé du matin | Un bouton : postes allumés (disques, redémarrages, antivirus) et imprimantes, l'encre la plus basse en premier. Rien n'est lu sans clic |
| Imprimantes | Page d'administration en un clic, encres, compteur, état, en SNMP lecture seule ; ajout par IP ou par le scanner |
| Fiche | Téléphones, imprimantes et autres appareils : lien, port de switch, emplacement, note. Postes : Système, matériel, disques, réseau, sécurité, switch et port où il est branché, logiciels, services, processus, historique, note |
| Scanner | nmap : découverte, caméras, téléphones, DHCP pirate, imprimantes… ; appareils nouveaux depuis une référence. Demande [nmap avec Npcap](https://nmap.org/download.html#windows) et, pour les MAC, les droits administrateur |
| Téléphones IP, Caméras, Bornes Wi-Fi | Une page par famille : recherche adaptée, page d'administration en un clic, port de switch, qui répond |
| Switchs | Ports, VLAN, PoE, appareil branché, ports libres depuis N jours, en SNMP v2c ou v3 lecture seule ; commandes Cisco prêtes à coller |
| Maintenance | Erreurs 24 h, fichiers temporaires, spouleur, DISM + SFC, DNS, GPO, message, redémarrage |
| Fiche, onglet Office | Moteur d'OfficeToolkit : diagnostic, réinitialisation d'Outlook, identifiants Microsoft 365, licences, caches Teams et Office, réglages Voltn et WebDAV, réparation, mise à jour, désinstallation complète avec simulation, restauration. Pour l'utilisateur connecté ou un autre. La plupart existent aussi dans Maintenance, sur plusieurs postes |
| Utilisateurs | Comptes de l'Active Directory : verrouillés, mots de passe expirés ou bientôt, groupes, poste utilisé ; déverrouiller, donner un nouveau mot de passe. La liste reste en mémoire |
| Serveurs | Lecture seule : vue d'ensemble dessinée (hôtes, VM, chemin des copies, NAS), rôles, disques, services automatiques arrêtés, VM Hyper-V et points de contrôle oubliés, tâches Robocopy (résultat, mode miroir), logiciels de sauvegarde vus, NAS QNAP ou Synology en SNMP (place, disques) |
| Nouveau PC | Profils d'étapes (logiciels, AnyDesk, scripts, réglages, mises à jour) lancées dans l'ordre sur les PC cochés, puis un bilan par PC. Le PC doit déjà être dans le domaine |
| Réveiller | Depuis Parc ou la fiche : allume un PC par le réseau (Wake-on-LAN), par groupes de 5, puis vérifie qu'il répond |
| Logiciels | Quel poste a quel logiciel et quelle version, ou qui ne l'a pas ; installer un MSI ou un EXE ; désinstaller |
| Installer AnyDesk | Depuis la fiche ou Parc : installe votre MSI ou EXE sans fenêtre et règle le mot de passe d'accès. S'il est déjà installé, seul le mot de passe change |
| Scripts | Vos scripts PowerShell, lancés sur les postes cochés |
| Windows Update | Chercher et installer, depuis la fiche ou sur plusieurs postes. Ni nouvelle version de Windows, ni redémarrage automatique |
| Rapport | Page HTML à imprimer, avec ou sans les noms d'utilisateurs |
| Journal | Chaque action, poste par poste, avec le technicien ; export CSV |

### Pendant une action

- La liste du parc montre chaque poste : en attente, en cours avec le temps écoulé, puis fait, à voir ou échec. La barre du bas compte les postes réellement finis ; l'icône de la barre des tâches suit, en rouge s'il y a un échec.
- La fiche dit où on en est : essai de WinRM, passage par PsExec, signal de réveil envoyé.
- « Refaire sur les échecs » relance la même action sur les seuls postes en échec.
- Une notification Windows prévient à la fin d'une action que vous avez lancée, si l'application est derrière une autre fenêtre. Réglages permet de la couper. Aucune alerte automatique.
- Les animations s'arrêtent si elles sont désactivées dans Windows ; le texte reste.
- Clic droit sur un poste : les actions courantes, sur ce poste ou sur la sélection.

### États d'un poste

- **Prêt** : WinRM répond et votre compte est accepté.
- **Prêt, par PsExec** : WinRM fermé, le poste est allumé et son port 445 ou 139 est ouvert : PsExec peut activer WinRM.
- **Ping seulement** : l'adresse répond, mais rien d'autre. Pare-feu fermé, ou DNS périmé qui désigne un autre appareil. PsExec ne marchera pas : passer par la GPO.
- **Accès refusé** : WinRM répond, mais la lecture échoue avec ce compte.
- **Éteint** (« Hors ligne » dans les exports) / **Inconnu du DNS**.

### Sans WinRM

- **Fichiers** (fiche) et **Envoyer des fichiers** (Parc) passent par `C$` : port 445 ou 139. Un fichier déjà présent est gardé, ou renommé en `.old_<date>` si vous demandez le remplacement. `C:\Windows` est refusé.
- **Identifiant AnyDesk** : lu par `C$` ou par l'inventaire. Seuls l'identifiant et l'alias sont lus, jamais le mot de passe.
- **Secours PsExec** : si WinRM est fermé, l'application propose de lancer la même action par PsExec. Le code et le résultat passent par un dossier `C:\Windows\ParcToolkit-…` réservé aux administrateurs, supprimé à la fin.

### Réveiller un PC

- Le PC doit être branché par câble, réglé une fois (Maintenance, « Autoriser le réveil par le réseau »), et le « Wake on LAN » permis dans son BIOS. L'application ne peut pas vérifier le BIOS.
- Son adresse MAC doit être connue : un inventaire fait quand il est allumé suffit.
- Le signal ne traverse pas les routeurs. Pour un autre réseau, l'application le fait envoyer par un PC allumé de ce réseau (même début d'adresse, sur trois nombres). Rien n'est ouvert vers Internet.

## Sécurité

- Authentification Kerberos avec le compte qui lance l'application. Aucun mot de passe Windows enregistré. Les secrets SNMP sont chiffrés avec le compte Windows qui les saisit (DPAPI).
- Verrouillage : à l'ouverture, puis après 15 minutes sans clavier ni souris (Réglages). On déverrouille avec Windows Hello (PIN, empreinte, visage) ou le mot de passe Windows de la session, contrôlé par Windows. Trois mots de passe faux ferment l'application. Une action en cours continue. Lancée avec un autre compte (Maj + clic droit), l'application ne redemande rien à l'ouverture. Cela protège un PC laissé ouvert, sans remplacer le verrouillage de Windows (Windows + L).
- Annuaire : connexion signée et chiffrée au contrôleur de domaine, avec le compte qui lance l'application et ses droits, rien de plus. Un nouveau mot de passe est chiffré entre l'application et son moteur, et n'est jamais écrit dans le journal. Les comptes administrateurs sont refusés.
- PsExec sert à activer ou désactiver WinRM, et de secours quand WinRM est fermé. Il est téléchargé chez Microsoft après accord, et sa signature est contrôlée avant chaque usage.
- WinRM activé par l'application n'accepte que les adresses d'administration (pare-feu du poste).
- Toute action qui modifie un poste montre son effet et la liste des postes, et propose un essai sur un seul poste.
- Installateurs : signature affichée, empreinte SHA-256 vérifiée sur chaque poste avant le lancement.
- Mot de passe AnyDesk : chiffré (DPAPI) sur ce PC et seulement si vous choisissez de le retenir ; jamais dans le journal, ni en ligne de commande, ni en clair sur le réseau.
- Corrections Office : sauvegardées dans `%ProgramFiles%\ParcToolkit\Office`, réservé aux administrateurs. Réparation en ligne et désinstallation complète : un poste à la fois.
- Redémarrage sur plus de 5 postes : il faut retaper leur nombre.

Fiches, réglages et journal : `%APPDATA%\ParcToolkit`. Les fiches contiennent des noms d'utilisateurs et l'inventaire du parc.

WinRM ne peut être activé par l'application que sur Windows 10 et 11.

## Activer WinRM par GPO (recommandé pour tout le parc)

Configuration ordinateur > Stratégies :

1. Modèles d'administration > Composants Windows > Gestion à distance de Windows > Service WinRM : **Autoriser la gestion à distance du serveur via WinRM**, filtre IPv4 `*` (ce filtre désigne les adresses d'écoute du poste, pas celles de l'administrateur).
2. Paramètres Windows > Paramètres de sécurité > Services système : **Gestion à distance de Windows (WinRM)** en Automatique.
3. Pare-feu Windows, règle entrante prédéfinie **Gestion à distance de Windows (HTTP)**, profil Domaine, onglet Étendue : adresses distantes = poste d'administration.

## Code

- `src/ParcToolkit` : WPF .NET 8.
- `Scripts/Runner.ps1` : exécution en parallèle, locale ou WinRM. `Parc.Core.ps1` : actions sur les postes. `Parc.Local.ps1` : annuaire, tests, PsExec.
- `Scripts/Office.Core.ps1` et `Office.Remove.ps1` : copies sans modification d'OfficeToolkit ; `Office.Adapter.ps1` les adapte à l'usage à distance.
- `tests/Test-Engine.ps1` : essai réel du moteur, lancé à chaque compilation. **Il programme puis annule un redémarrage et change le pare-feu WinRM : à lancer sur une machine de test seulement.**

- `src/ParcToolkit/Network` : SNMP, lecture des switchs et nmap, repris de ScanTool.
- `tests/Test-Directory.ps1` : utilisateurs, essayés sur un service d'annuaire Microsoft jetable (AD LDS). **Installe un rôle Windows et change la stratégie de verrouillage : machine de test seulement.** Pas encore essayé sur un vrai contrôleur de domaine.
- `tests/Lock` : déverrouillage par mot de passe, essayé avec un compte local jetable. **Le code PIN et l'empreinte ne peuvent pas être essayés à la compilation.**
- `ParcToolkit.exe --essai resultat.txt` : parc fictif mais vraies actions, pour vérifier l'enchaînement attente, en cours, résultat, arrêt et « Refaire ». À lancer sur une machine de test, pas sur un poste du parc.
- `tests/Network` : switch **simulé** rejoué en SNMP. Avec un relevé réel : `dotnet run --project tests/Network -- releve-switch.txt`. **La lecture des switchs n'a pas encore été essayée sur du vrai matériel.**

Créer une release : Actions > Build > Run workflow, saisir la version.

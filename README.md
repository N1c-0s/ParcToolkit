# Parc Toolkit

Application Windows pour gérer un parc de postes du domaine par WinRM, sans agent. Elle tourne seulement sur le poste d'administration.

![Fiche d'un poste, données fictives](https://raw.githubusercontent.com/N1c-0s/ParcToolkit/captures/03-fiche-pc.png)

## Première utilisation

1. Lancer `ParcToolkit.exe` avec un compte administrateur des postes (Maj + clic droit > Exécuter en tant qu'autre utilisateur). Rien à installer.
2. **Réglages** : vérifier les adresses d'administration. Ce PC doit avoir une adresse fixe.
3. **Parc** : ajouter un seul poste de test, le cocher, puis « Tester la connexion ».
4. S'il affiche « WinRM fermé » : « Activer WinRM (PsExec) ». Puis « Inventorier », et double-clic pour ouvrir sa fiche.
5. Si tout va bien : « Charger depuis l'Active Directory ».

`ParcToolkit.exe --demo` ouvre l'application avec un parc fictif, sans rien lancer.

L'exécutable n'est pas signé : SmartScreen peut demander « Informations complémentaires » > « Exécuter quand même ».

## Ce que fait la version 0.6

| Page | Contenu |
|---|---|
| Recherche | Un poste par nom, utilisateur, IP, MAC ou numéro de série ; sinon un appareil du réseau ou un port de switch |
| Parc | Active Directory, CSV ou saisie ; état, inventaire, alertes ; actions sur les postes cochés ; export CSV |
| Relevé du matin | Un bouton : postes allumés (disques, redémarrages, antivirus) et imprimantes, l'encre la plus basse en premier. Rien n'est lu sans clic |
| Imprimantes | Page d'administration en un clic, encres, compteur, état, en SNMP lecture seule ; ajout par IP ou par le scanner |
| Fiche | Téléphones, imprimantes et autres appareils : lien, port de switch, emplacement, note. Postes : Système, matériel, disques, réseau, sécurité, switch et port où il est branché, logiciels, services, processus, historique, note |
| Scanner | nmap : découverte, caméras, téléphones, DHCP pirate, imprimantes… ; appareils nouveaux depuis une référence. Demande [nmap avec Npcap](https://nmap.org/download.html#windows) et, pour les MAC, les droits administrateur |
| Téléphones IP, Caméras, Bornes Wi-Fi | Une page par famille : recherche adaptée, page d'administration en un clic, port de switch, qui répond |
| Switchs | Ports, VLAN, PoE, appareil branché, ports libres depuis N jours, en SNMP v2c ou v3 lecture seule ; commandes Cisco prêtes à coller |
| Maintenance | Erreurs 24 h, fichiers temporaires, spouleur, DISM + SFC, DNS, GPO, message, redémarrage |
| Fiche, onglet Office | Moteur d'OfficeToolkit : diagnostic, réinitialisation d'Outlook, identifiants Microsoft 365, licences, caches Teams et Office, réglages Voltn et WebDAV, réparation, mise à jour, désinstallation complète avec simulation, restauration. Pour l'utilisateur connecté ou un autre. La plupart existent aussi dans Maintenance, sur plusieurs postes |
| Serveurs | Lecture seule : rôles, disques, services automatiques arrêtés, VM Hyper-V et points de contrôle oubliés, tâches Robocopy (résultat, mode miroir), logiciels de sauvegarde vus, NAS QNAP ou Synology en SNMP (place, disques) |
| Logiciels | Quel poste a quel logiciel et quelle version, ou qui ne l'a pas ; installer un MSI ou un EXE ; désinstaller |
| Installer AnyDesk | Depuis la fiche ou Parc : installe votre MSI ou EXE sans fenêtre et règle le mot de passe d'accès. S'il est déjà installé, seul le mot de passe change |
| Scripts | Vos scripts PowerShell, lancés sur les postes cochés |
| Windows Update | Chercher et installer, depuis la fiche ou sur plusieurs postes. Ni nouvelle version de Windows, ni redémarrage automatique |
| Rapport | Page HTML à imprimer, avec ou sans les noms d'utilisateurs |
| Journal | Chaque action, poste par poste, avec le technicien ; export CSV |

### États d'un poste

- **Prêt** : WinRM répond et votre compte est accepté.
- **WinRM fermé** : le poste est allumé et son port 445 ou 139 est ouvert : PsExec peut activer WinRM.
- **Ping seulement** : l'adresse répond, mais rien d'autre. Pare-feu fermé, ou DNS périmé qui désigne un autre appareil. PsExec ne marchera pas : passer par la GPO.
- **Accès refusé** : WinRM répond, mais la lecture échoue avec ce compte.
- **Hors ligne** / **Inconnu du DNS**.

### Sans WinRM

- **Fichiers** (fiche) et **Envoyer des fichiers** (Parc) passent par `C$` : port 445 ou 139. Un fichier déjà présent est gardé, ou renommé en `.old_<date>` si vous demandez le remplacement. `C:\Windows` est refusé.
- **Identifiant AnyDesk** : lu par `C$` ou par l'inventaire. Seuls l'identifiant et l'alias sont lus, jamais le mot de passe.
- **Secours PsExec** : si WinRM est fermé, l'application propose de lancer la même action par PsExec. Le code et le résultat passent par un dossier `C:\Windows\ParcToolkit-…` réservé aux administrateurs, supprimé à la fin.

## Sécurité

- Authentification Kerberos avec le compte qui lance l'application. Aucun mot de passe Windows demandé ni enregistré. Les secrets SNMP sont chiffrés avec le compte Windows qui les saisit (DPAPI).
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
- `tests/Network` : switch **simulé** rejoué en SNMP. Avec un relevé réel : `dotnet run --project tests/Network -- releve-switch.txt`. **La lecture des switchs n'a pas encore été essayée sur du vrai matériel.**

Créer une release : Actions > Build > Run workflow, saisir la version.

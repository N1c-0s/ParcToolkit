# Parc Toolkit

Application Windows pour gérer un parc de postes du domaine par WinRM, sans agent. Elle tourne seulement sur le poste d'administration.

![Fiche d'un poste, données fictives](https://raw.githubusercontent.com/N1c-0s/ParcToolkit/captures/2-fiche.png)

## Première utilisation

1. Lancer `ParcToolkit.exe` avec un compte administrateur des postes (Maj + clic droit > Exécuter en tant qu'autre utilisateur). Rien à installer.
2. **Réglages** : vérifier les adresses d'administration. Ce PC doit avoir une adresse fixe.
3. **Parc** : ajouter un seul poste de test, le cocher, puis « Tester la connexion ».
4. S'il affiche « WinRM fermé » : « Activer WinRM (PsExec) ». Puis « Inventorier », et double-clic pour ouvrir sa fiche.
5. Si tout va bien : « Charger depuis l'Active Directory ».

`ParcToolkit.exe --demo` ouvre l'application avec un parc fictif, sans rien lancer.

L'exécutable n'est pas signé : SmartScreen peut demander « Informations complémentaires » > « Exécuter quand même ».

## Ce que fait la version 0.1 (V1a)

| Page | Contenu |
|---|---|
| Recherche | Un poste par nom, utilisateur, IP, MAC ou numéro de série |
| Parc | Active Directory, CSV ou saisie ; état, inventaire, alertes ; actions sur les postes cochés ; export CSV |
| Fiche | Système, matériel, disques, réseau, sécurité, logiciels, services, processus, historique, note |
| Maintenance | Erreurs 24 h, fichiers temporaires, spouleur, DISM + SFC, DNS, GPO, message, redémarrage |
| Journal | Chaque action, poste par poste, avec le technicien ; export CSV |

### États d'un poste

- **Prêt** : WinRM répond et votre compte est accepté.
- **WinRM fermé** : le poste est allumé, WinRM non.
- **Accès refusé** : WinRM répond, mais la lecture échoue avec ce compte.
- **Hors ligne** / **Inconnu du DNS**.

## Sécurité

- Authentification Kerberos avec le compte qui lance l'application. Aucun mot de passe demandé ni enregistré.
- PsExec sert seulement à activer ou désactiver WinRM. Il est téléchargé chez Microsoft après accord, et sa signature est contrôlée avant chaque usage.
- WinRM activé par l'application n'accepte que les adresses d'administration (pare-feu du poste).
- Toute action qui modifie un poste montre son effet et la liste des postes, et propose un essai sur un seul poste.
- Redémarrage sur plus de 5 postes : il faut retaper leur nombre.

Fiches, réglages et journal : `%APPDATA%\ParcToolkit`. Les fiches contiennent des noms d'utilisateurs et l'inventaire du parc.

## Activer WinRM par GPO (recommandé pour tout le parc)

Configuration ordinateur > Stratégies :

1. Modèles d'administration > Composants Windows > Gestion à distance de Windows > Service WinRM : **Autoriser la gestion à distance du serveur via WinRM**, filtre IPv4 `*` (ce filtre désigne les adresses d'écoute du poste, pas celles de l'administrateur).
2. Paramètres Windows > Paramètres de sécurité > Services système : **Gestion à distance de Windows (WinRM)** en Automatique.
3. Pare-feu Windows, règle entrante prédéfinie **Gestion à distance de Windows (HTTP)**, profil Domaine, onglet Étendue : adresses distantes = poste d'administration.

## Code

- `src/ParcToolkit` : WPF .NET 8.
- `Scripts/Runner.ps1` : exécution en parallèle, locale ou WinRM. `Parc.Core.ps1` : actions sur les postes. `Parc.Local.ps1` : annuaire, tests, PsExec.
- `tests/Test-Engine.ps1` : essai réel du moteur, lancé à chaque compilation. **Il programme puis annule un redémarrage et change le pare-feu WinRM : à lancer sur une machine de test seulement.**

Créer une release : Actions > Build > Run workflow, saisir la version.

## Suite

- **V1b** : scanner réseau (NetScanAdmin) et carte des switchs (SwitchMap), reliés aux fiches par MAC, IP et nom.
- **V2** : actions d'Office Toolkit sur un ou plusieurs postes.
- **V3** : scripts personnels, installation de logiciels, Windows Update, rapports.

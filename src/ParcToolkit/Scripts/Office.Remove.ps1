#Requires -Version 5.1
<#
.SYNOPSIS
    Désinstallation complète d'Office (2013 à 2024 et Microsoft 365), en remplacement de l'outil Microsoft.

.DESCRIPTION
    Étapes, dans l'ordre :
      1. Inventaire : produits Click-to-Run et MSI détectés.
      2. Point de restauration système (si Windows l'autorise).
      3. Fermeture des applications Office.
      4. Retrait des clés de produit en volume (OSPP.VBS /unpkey), sauf -KeepLicenses.
      5. Désinstallation officielle :
           - Click-to-Run : Office Deployment Tool (setup.exe + <Remove All="TRUE"/>) s'il est fourni,
             sinon les commandes de désinstallation enregistrées par Office (OfficeClickToRun.exe ... DisplayLevel=False).
           - MSI (Office 2013/2016 en MSI) : msiexec /x {ProductCode} /qn.
      6. Nettoyage des restes : service ClickToRunSvc, tâches planifiées Office, dossiers d'installation,
         clés Click-to-Run, entrées « Programmes et fonctionnalités » orphelines, raccourcis cassés,
         licences et cache d'identité de chaque utilisateur (renommés, pas supprimés).
      7. Rapport : ce qui reste, code de sortie.

    Ce qui est conservé : profils Outlook, signatures, fichiers .pst/.ost, documents, OneDrive, Teams.

    Sécurité :
      - -Simulation affiche tout ce qui serait fait, sans rien modifier. À lancer en premier.
      - Sans -Force, il faut taper OUI pour confirmer.
      - Les clés de registre sont exportées en .reg avant suppression (C:\OfficeToolkit\Sauvegardes).
      - Journal complet : C:\OfficeToolkit\Desinstallation_<date>.log

.PARAMETER Simulation
    N'effectue aucune modification ; liste les actions prévues.
.PARAMETER Force
    Pas de confirmation (déploiement à distance, GPO, RMM).
.PARAMETER OdtSetup
    Chemin vers setup.exe de l'Office Deployment Tool. Par défaut : setup.exe à côté du script, s'il existe.
.PARAMETER SkipUninstall
    Saute la désinstallation officielle et ne fait que le nettoyage (2e passage après redémarrage).
.PARAMETER KeepLicenses
    Ne retire pas les clés de produit en volume et ne touche pas aux licences des utilisateurs.
.PARAMETER SkipUserCleanup
    Ne touche pas aux profils utilisateurs.
.PARAMETER Reboot
    Redémarre le PC à la fin (après 60 secondes) si nécessaire.

.EXAMPLE
    .\Remove-OfficeComplete.ps1 -Simulation
.EXAMPLE
    .\Remove-OfficeComplete.ps1
.EXAMPLE
    .\Remove-OfficeComplete.ps1 -Force -Reboot          # déploiement silencieux
.EXAMPLE
    .\Remove-OfficeComplete.ps1 -SkipUninstall          # nettoyage seul, après redémarrage

.NOTES
    Version 1.0 (décembre 2026). Codes de sortie : 0 = terminé, 3010 = redémarrage nécessaire,
    1 = erreurs (voir le journal), 2 = annulé, 5 = droits administrateur manquants.
#>
[CmdletBinding()]
param(
    [switch]$Simulation,
    [switch]$Force,
    [string]$OdtSetup,
    [switch]$SkipUninstall,
    [switch]$KeepLicenses,
    [switch]$SkipUserCleanup,
    [switch]$Reboot
)

$ErrorActionPreference = 'Continue'
$Script:Errors = 0
$Script:NeedReboot = $false
$Script:Root = 'C:\OfficeToolkit'
New-Item -ItemType Directory -Force -Path $Script:Root | Out-Null
$Script:Stamp = '{0:yyyyMMdd_HHmmss}' -f (Get-Date)
$Script:LogFile = Join-Path $Script:Root ("Desinstallation_{0}.log" -f $Script:Stamp)
$Script:BackupDir = Join-Path $Script:Root ("Sauvegardes\Desinstallation_{0}" -f $Script:Stamp)

# ---------------------------------------------------------------------------
function Write-Log {
    param([string]$Message, [ValidateSet('INFO','OK','ATTENTION','ERREUR','ETAPE','SIMULATION')][string]$Level = 'INFO')
    $line = '{0:HH:mm:ss} [{1}] {2}' -f (Get-Date), $Level, $Message
    Add-Content -LiteralPath $Script:LogFile -Value $line -Encoding UTF8
    if ($Global:OTK_APP) {
        $lv = switch ($Level) { 'ETAPE' { 'INFO' } 'SIMULATION' { 'INFO' } default { $Level } }
        $msg = $Message
        if ($Level -eq 'SIMULATION') { $msg = "[Simulation] $Message" }
        Write-Host ('OTK|{0}|{1}' -f $lv, $msg)
        if ($Level -eq 'ERREUR') { $Script:Errors++ }
        return
    }
    $color = switch ($Level) { 'OK' {'Green'} 'ATTENTION' {'Yellow'} 'ERREUR' {'Red'} 'ETAPE' {'Cyan'} 'SIMULATION' {'Magenta'} default {'Gray'} }
    Write-Host $line -ForegroundColor $color
    if ($Level -eq 'ERREUR') { $Script:Errors++ }
}

function Step { param([string]$Title) Write-Log ('==== {0} ====' -f $Title) 'ETAPE' }

# Exécute une action destructive, ou la décrit en mode simulation
function Invoke-Change {
    param([string]$Description, [scriptblock]$Action)
    if ($Simulation) { Write-Log $Description 'SIMULATION'; return $true }
    try {
        & $Action
        Write-Log $Description 'OK'
        return $true
    } catch {
        Write-Log ("{0} : ÉCHEC - {1}" -f $Description, $_.Exception.Message) 'ERREUR'
        return $false
    }
}

function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# ---------------------------------------------------------------------------
# Inventaire
# ---------------------------------------------------------------------------
$Script:UninstallRoots = @(
    'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
    'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall'
)

function Get-UninstallEntries {
    foreach ($root in $Script:UninstallRoots) {
        foreach ($k in Get-ChildItem -LiteralPath $root -ErrorAction SilentlyContinue) {
            $p = Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue
            if (-not $p.DisplayName) { continue }
            [pscustomobject]@{
                Key             = $k.PSPath
                KeyName         = $k.PSChildName
                DisplayName     = $p.DisplayName
                DisplayVersion  = $p.DisplayVersion
                UninstallString = $p.UninstallString
                WindowsInstaller= $p.WindowsInstaller
                SystemComponent = $p.SystemComponent
            }
        }
    }
}

function Get-C2RProducts {
    Get-UninstallEntries | Where-Object { $_.UninstallString -match 'OfficeClickToRun\.exe' }
}

function Get-MsiOfficeProducts {
    # Produits Office MSI : code produit {90xx....} ou {91xx....}, suites et applications principales
    Get-UninstallEntries | Where-Object {
        $_.WindowsInstaller -eq 1 -and
        $_.KeyName -match '^\{9[01][0-9A-F]{6}-' -and
        $_.SystemComponent -ne 1 -and
        $_.DisplayName -match 'Microsoft (Office|Outlook|Word|Excel|PowerPoint|Access|Publisher|OneNote|Visio|Project|InfoPath|Lync|Skype)'
    }
}

# ---------------------------------------------------------------------------
# Désinstallation officielle
# ---------------------------------------------------------------------------
function Stop-OfficeApps {
    $names = 'OUTLOOK','WINWORD','EXCEL','POWERPNT','MSACCESS','MSPUB','ONENOTE','ONENOTEM','lync','VISIO','WINPROJ','INFOPATH','GROOVE','MSOSYNC','MSOUC','OfficeC2RClient','IntegratedOffice','communicator','ucmapi'
    foreach ($p in Get-Process -Name $names -ErrorAction SilentlyContinue) {
        Invoke-Change ("Arrêt du processus {0} (PID {1})" -f $p.ProcessName, $p.Id) { Stop-Process -Id $p.Id -Force -ErrorAction Stop } | Out-Null
    }
}

function Remove-VolumeKeys {
    $ospp = @(
        "$env:ProgramFiles\Microsoft Office\Office16\OSPP.VBS",
        "${env:ProgramFiles(x86)}\Microsoft Office\Office16\OSPP.VBS",
        "$env:ProgramFiles\Microsoft Office\Office15\OSPP.VBS",
        "${env:ProgramFiles(x86)}\Microsoft Office\Office15\OSPP.VBS"
    ) | Where-Object { Test-Path -LiteralPath $_ }
    if (-not $ospp) { Write-Log 'OSPP.VBS absent : pas de clé en volume à retirer.'; return }
    foreach ($osppFile in $ospp) {
        $out = & cscript.exe //nologo $osppFile /dstatus 2>&1
        $keys = @()
        foreach ($l in $out) {
            if ($l -match '(Last 5 characters of installed product key|5 derniers caractères de la clé de produit installée)\s*:\s*([A-Z0-9]{5})') { $keys += $Matches[2] }
        }
        if ($keys.Count -eq 0) { Write-Log "Aucune clé installée selon $osppFile." }
        foreach ($k in ($keys | Sort-Object -Unique)) {
            Invoke-Change ("Retrait de la clé de produit se terminant par {0}" -f $k) {
                $null = & cscript.exe //nologo $osppFile /unpkey:$k 2>&1
            } | Out-Null
        }
    }
}

function Wait-ProcessExit {
    param($Process, [int]$TimeoutMinutes = 60)
    if (-not $Process) { return $null }
    if (-not $Process.WaitForExit($TimeoutMinutes * 60 * 1000)) {
        Write-Log "Délai de $TimeoutMinutes min dépassé pour $($Process.ProcessName)." 'ERREUR'
        return $null
    }
    return $Process.ExitCode
}

function Wait-C2RIdle {
    # La désinstallation Click-to-Run se poursuit dans le service après la fin du processus lancé.
    # Avec -KeyPath : attend la disparition de ce produit ; sinon : de tous les produits Click-to-Run.
    param([string]$KeyPath, [int]$TimeoutMinutes = 45)
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    while ((Get-Date) -lt $deadline) {
        if ($KeyPath) { if (-not (Test-Path -LiteralPath $KeyPath)) { return } }
        elseif (@(Get-C2RProducts).Count -eq 0) { return }
        Start-Sleep -Seconds 15
    }
    Write-Log "Produit Click-to-Run encore enregistré après $TimeoutMinutes min." 'ATTENTION'
}

function Uninstall-C2RWithOdt {
    param([string]$Setup)
    $xml = Join-Path $Script:Root ("RemoveAll_{0}.xml" -f $Script:Stamp)
    $content = @'
<Configuration>
  <Remove All="TRUE" />
  <Display Level="None" AcceptEULA="TRUE" />
  <Property Name="FORCEAPPSHUTDOWN" Value="TRUE" />
</Configuration>
'@
    if ($Simulation) { Write-Log "Désinstallation Click-to-Run avec ODT : `"$Setup`" /configure $xml (Remove All)" 'SIMULATION'; return }
    Set-Content -LiteralPath $xml -Value $content -Encoding UTF8
    Write-Log "Lancement de l'Office Deployment Tool : $Setup /configure $xml"
    $p = Start-Process -FilePath $Setup -ArgumentList ('/configure "{0}"' -f $xml) -PassThru -WindowStyle Hidden
    $code = Wait-ProcessExit $p 90
    Write-Log "ODT terminé, code $code"
    if ($code -ne 0 -and $code -ne 3010) { Write-Log "Code de retour ODT inattendu ($code) : le nettoyage va quand même retirer les restes." 'ATTENTION' }
    if ($code -eq 3010) { $Script:NeedReboot = $true }
}

function Uninstall-C2RWithArp {
    $products = @(Get-C2RProducts)
    foreach ($prod in $products) {
        $u = $prod.UninstallString
        if ($u -notmatch '^\s*"([^"]+)"\s*(.*)$') {
            Write-Log "Commande de désinstallation illisible pour $($prod.DisplayName) : $u" 'ERREUR'; continue
        }
        $exe = $Matches[1]; $arguments = $Matches[2]
        if ($arguments -notmatch 'DisplayLevel=') { $arguments += ' DisplayLevel=False' }
        if ($arguments -notmatch 'forceappshutdown=') { $arguments += ' forceappshutdown=True' }
        if (-not (Test-Path -LiteralPath $exe)) {
            Write-Log "OfficeClickToRun.exe absent pour $($prod.DisplayName) : l'entrée sera traitée au nettoyage." 'ATTENTION'; continue
        }
        if ($Simulation) { Write-Log "Désinstallation de $($prod.DisplayName) : `"$exe`" $arguments" 'SIMULATION'; continue }
        Write-Log "Désinstallation de $($prod.DisplayName)"
        Write-Log "  `"$exe`" $arguments"
        $p = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru -WindowStyle Hidden
        $code = Wait-ProcessExit $p 60
        Write-Log "  terminé, code $code"
        Wait-C2RIdle -KeyPath $prod.Key
    }
}

function Uninstall-Msi {
    $products = @(Get-MsiOfficeProducts)
    if ($products.Count -eq 0) { Write-Log 'Aucun produit Office MSI.'; return }
    foreach ($prod in $products) {
        $args1 = '/x {0} /qn /norestart REBOOT=ReallySuppress' -f $prod.KeyName
        if ($Simulation) { Write-Log "Désinstallation MSI de $($prod.DisplayName) : msiexec.exe $args1" 'SIMULATION'; continue }
        Write-Log "Désinstallation MSI de $($prod.DisplayName) ($($prod.KeyName))"
        $p = Start-Process -FilePath 'msiexec.exe' -ArgumentList $args1 -PassThru -WindowStyle Hidden
        $code = Wait-ProcessExit $p 60
        switch ($code) {
            0       { Write-Log "  $($prod.DisplayName) désinstallé." 'OK' }
            3010    { Write-Log "  $($prod.DisplayName) désinstallé, redémarrage nécessaire." 'OK'; $Script:NeedReboot = $true }
            1605    { Write-Log "  $($prod.DisplayName) déjà absent." }
            default { Write-Log "  msiexec code $code pour $($prod.DisplayName) : voir le journal Windows Installer." 'ERREUR' }
        }
    }
}

# ---------------------------------------------------------------------------
# Nettoyage
# ---------------------------------------------------------------------------
function Backup-And-RemoveKey {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $regPath = $Path -replace '^HKLM:\\', 'HKLM\' -replace '^Registry::HKEY_LOCAL_MACHINE\\', 'HKLM\' -replace '^Microsoft\.PowerShell\.Core\\Registry::HKEY_LOCAL_MACHINE\\', 'HKLM\'
    Invoke-Change "Suppression de la clé $regPath" {
        New-Item -ItemType Directory -Force -Path $Script:BackupDir | Out-Null
        $file = Join-Path $Script:BackupDir (($regPath -replace '[\\: ]', '_') + '.reg')
        $null = & reg.exe export $regPath $file /y 2>&1
        if ($LASTEXITCODE -ne 0) { throw "export impossible, clé conservée" }
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
    } | Out-Null
}

function Remove-FolderSafe {
    param([string]$Path)
    if (-not $Path -or -not (Test-Path -LiteralPath $Path)) { return }
    $ok = Invoke-Change "Suppression du dossier $Path" { Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop }
    if (-not $ok -and -not $Simulation) {
        Write-Log "  Fichiers verrouillés dans $Path : redémarrer puis relancer avec -SkipUninstall." 'ATTENTION'
        $Script:NeedReboot = $true
    }
}

function Remove-C2RService {
    $svc = Get-Service -Name 'ClickToRunSvc' -ErrorAction SilentlyContinue
    if (-not $svc) { return }
    Invoke-Change 'Arrêt et suppression du service ClickToRunSvc' {
        if ($svc.Status -ne 'Stopped') { Stop-Service -Name 'ClickToRunSvc' -Force -ErrorAction SilentlyContinue }
        $null = & sc.exe delete ClickToRunSvc 2>&1
        if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 1060) { throw "sc.exe delete code $LASTEXITCODE" }
    } | Out-Null
}

function Remove-OfficeTasks {
    $tasks = Get-ScheduledTask -TaskPath '\Microsoft\Office\' -ErrorAction SilentlyContinue |
        Where-Object { $_.TaskName -match 'Office|ClickToRun|Subscription|OfficeTelemetry' -and $_.TaskName -notmatch 'OneDrive|Teams' }
    foreach ($t in $tasks) {
        Invoke-Change "Suppression de la tâche planifiée $($t.TaskPath)$($t.TaskName)" {
            Unregister-ScheduledTask -TaskName $t.TaskName -TaskPath $t.TaskPath -Confirm:$false -ErrorAction Stop
        } | Out-Null
    }
}

function Remove-OrphanUninstallEntries {
    foreach ($e in Get-UninstallEntries) {
        $isOffice = ($e.UninstallString -match 'OfficeClickToRun\.exe') -or
                    ($e.KeyName -match '^(O365|Office|ProPlus|Standard|HomeBusiness|HomeStudent|Professional|Visio|Project).*(Retail|Volume)' )
        if (-not $isOffice) { continue }
        $exe = $null
        if ($e.UninstallString -match '^\s*"([^"]+)"') { $exe = $Matches[1] }
        if ($exe -and (Test-Path -LiteralPath $exe) -and -not $Simulation) { continue }
        Backup-And-RemoveKey $e.Key
    }
}

function Remove-BrokenShortcuts {
    $dirs = @("$env:ProgramData\Microsoft\Windows\Start Menu\Programs", "$env:PUBLIC\Desktop")
    foreach ($u in Get-ChildItem -LiteralPath (Split-Path -Parent $env:PUBLIC) -Directory -ErrorAction SilentlyContinue) {
        $dirs += (Join-Path $u.FullName 'AppData\Roaming\Microsoft\Windows\Start Menu\Programs')
        $dirs += (Join-Path $u.FullName 'Desktop')
        $dirs += (Join-Path $u.FullName 'AppData\Roaming\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar')
    }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($d in $dirs | Where-Object { Test-Path -LiteralPath $_ }) {
        foreach ($lnk in Get-ChildItem -LiteralPath $d -Filter '*.lnk' -Recurse -ErrorAction SilentlyContinue) {
            try { $target = $shell.CreateShortcut($lnk.FullName).TargetPath } catch { continue }
            if ($target -match '\\Microsoft Office( 15| 16)?\\|\\Microsoft Office\\root\\' -and ($Simulation -or -not (Test-Path -LiteralPath $target))) {
                Invoke-Change "Suppression du raccourci $($lnk.FullName)" { Remove-Item -LiteralPath $lnk.FullName -Force -ErrorAction Stop } | Out-Null
            }
        }
    }
    $folder = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Microsoft Office Tools"
    if (Test-Path -LiteralPath $folder) { Remove-FolderSafe $folder }
}

function Clear-UserLicensing {
    $base = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    foreach ($k in Get-ChildItem -LiteralPath $base -ErrorAction SilentlyContinue) {
        $sid = $k.PSChildName
        if ($sid -notmatch '^S-1-5-21-' -or $sid -match '\.bak$') { continue }
        $prof = (Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue).ProfileImagePath
        if (-not $prof -or -not (Test-Path -LiteralPath $prof)) { continue }
        $user = Split-Path -Leaf $prof
        Write-Log "Profil $user"

        foreach ($sub in 'AppData\Local\Microsoft\Office\Licenses','AppData\Local\Microsoft\OneAuth','AppData\Local\Microsoft\IdentityCache') {
            $f = Join-Path $prof $sub
            if (Test-Path -LiteralPath $f) {
                Invoke-Change "  Renommage de $f" { Rename-Item -LiteralPath $f -NewName ('{0}.old_{1}' -f (Split-Path -Leaf $f), $Script:Stamp) -ErrorAction Stop } | Out-Null
            }
        }

        $loaded = Test-Path -LiteralPath "Registry::HKEY_USERS\$sid"
        $hive = "Registry::HKEY_USERS\$sid"; $mounted = $false
        if (-not $loaded) {
            $nt = Join-Path $prof 'NTUSER.DAT'
            if ($Simulation) { Write-Log "  Registre de $user non chargé : il serait chargé temporairement." 'SIMULATION'; continue }
            $null = & reg.exe load 'HKU\OTK_UNINST' $nt 2>&1
            if ($LASTEXITCODE -ne 0) { Write-Log "  Registre de $user non chargeable (en cours d'utilisation ?)." 'ATTENTION'; continue }
            $hive = 'Registry::HKEY_USERS\OTK_UNINST'; $mounted = $true
        }
        try {
            foreach ($sub in 'Software\Microsoft\Office\16.0\Common\Licensing','Software\Microsoft\Office\16.0\Common\Identity','Software\Microsoft\Office\15.0\Common\Licensing') {
                $kp = "$hive\$sub"
                if (Test-Path -LiteralPath $kp) {
                    $leaf = Split-Path -Leaf $sub
                    Invoke-Change "  Renommage de HKU\$user\$sub" {
                        New-Item -ItemType Directory -Force -Path $Script:BackupDir | Out-Null
                        $regKey = ($kp -replace '^Registry::HKEY_USERS\\', 'HKU\')
                        $null = & reg.exe export $regKey (Join-Path $Script:BackupDir ("{0}_{1}.reg" -f $user, ($sub -replace '\\', '_'))) /y 2>&1
                        Rename-Item -LiteralPath $kp -NewName ('{0}.old_{1}' -f $leaf, $Script:Stamp) -ErrorAction Stop
                    } | Out-Null
                }
            }
        } finally {
            if ($mounted) {
                [gc]::Collect(); [gc]::WaitForPendingFinalizers(); Start-Sleep -Milliseconds 500
                $null = & reg.exe unload 'HKU\OTK_UNINST' 2>&1
            }
        }
    }
}

function Invoke-Cleanup {
    Step 'Nettoyage des restes'
    Remove-C2RService
    Remove-OfficeTasks

    foreach ($p in Get-Process -Name 'OfficeClickToRun','OfficeC2RClient','AppVShNotify' -ErrorAction SilentlyContinue) {
        Invoke-Change "Arrêt de $($p.ProcessName)" { Stop-Process -Id $p.Id -Force -ErrorAction Stop } | Out-Null
    }

    $folders = @(
        "$env:ProgramFiles\Microsoft Office\root",
        "${env:ProgramFiles(x86)}\Microsoft Office\root",
        "$env:ProgramFiles\Microsoft Office\Office15",
        "$env:ProgramFiles\Microsoft Office\Office16",
        "${env:ProgramFiles(x86)}\Microsoft Office\Office15",
        "${env:ProgramFiles(x86)}\Microsoft Office\Office16",
        "$env:ProgramFiles\Microsoft Office\PackageManifests",
        "$env:ProgramFiles\Microsoft Office\PackageSunrise",
        "$env:ProgramFiles\Microsoft Office\Updates",
        "${env:ProgramFiles(x86)}\Microsoft Office\Updates",
        "$env:ProgramFiles\Microsoft Office 15",
        "$env:ProgramFiles\Microsoft Office 16",
        "${env:ProgramFiles(x86)}\Microsoft Office 15",
        "${env:ProgramFiles(x86)}\Microsoft Office 16",
        "$env:CommonProgramFiles\Microsoft Shared\ClickToRun",
        "${env:CommonProgramFiles(x86)}\Microsoft Shared\ClickToRun",
        "$env:ProgramData\Microsoft\ClickToRun",
        "$env:ProgramData\Microsoft\Office\ClickToRunPackageLocker"
    ) | Select-Object -Unique
    foreach ($f in $folders) { Remove-FolderSafe $f }

    # Dossiers parents vides
    foreach ($f in "$env:ProgramFiles\Microsoft Office", "${env:ProgramFiles(x86)}\Microsoft Office") {
        if ((Test-Path -LiteralPath $f) -and -not (Get-ChildItem -LiteralPath $f -Force -ErrorAction SilentlyContinue)) { Remove-FolderSafe $f }
    }

    foreach ($k in @(
        'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\ClickToRun',
        'HKLM:\SOFTWARE\Microsoft\Office\15.0\ClickToRun',
        'HKLM:\SOFTWARE\Microsoft\Office\16.0\ClickToRun',
        'HKLM:\SOFTWARE\Microsoft\AppVISV',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\AppVISV',
        'HKLM:\SOFTWARE\Microsoft\Office\16.0\Common\Licensing',
        'HKLM:\SOFTWARE\Microsoft\Office\15.0\Common\Licensing'
    )) { Backup-And-RemoveKey $k }

    Remove-OrphanUninstallEntries
    Remove-BrokenShortcuts
    if (-not $SkipUserCleanup -and -not $KeepLicenses) {
        Step 'Licences et cache d''identité des utilisateurs'
        Clear-UserLicensing
    }
}

# ---------------------------------------------------------------------------
# Programme principal
# ---------------------------------------------------------------------------
if (-not (Test-IsAdmin)) {
    Write-Host 'Ce script doit être lancé en administrateur (clic droit > Exécuter en tant qu''administrateur).' -ForegroundColor Red
    exit 5
}

$mode = 'RÉEL'
if ($Simulation) { $mode = 'SIMULATION (aucune modification)' }
Write-Log "Désinstallation complète d'Office - poste $env:COMPUTERNAME - mode $mode"
Write-Log "Journal : $Script:LogFile"

Step 'Inventaire'
$c2r = @(Get-C2RProducts)
$msi = @(Get-MsiOfficeProducts)
foreach ($p in $c2r) { Write-Log ("Click-to-Run : {0} {1}" -f $p.DisplayName, $p.DisplayVersion) }
foreach ($p in $msi) { Write-Log ("MSI : {0} {1} {2}" -f $p.DisplayName, $p.DisplayVersion, $p.KeyName) }
$cfg = 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration'
if (Test-Path -LiteralPath $cfg) {
    $c = Get-ItemProperty -LiteralPath $cfg
    Write-Log ("Configuration C2R : {0} | {1} | {2}" -f $c.ProductReleaseIds, $c.VersionToReport, $c.Platform)
}
if ($c2r.Count -eq 0 -and $msi.Count -eq 0) { Write-Log 'Aucun produit Office enregistré : seul le nettoyage des restes sera fait.' 'ATTENTION' }

if (-not $OdtSetup) {
    if ($PSScriptRoot) {
        $candidate = Join-Path $PSScriptRoot 'setup.exe'
        if (Test-Path -LiteralPath $candidate) { $OdtSetup = $candidate }
    }
}
if ($OdtSetup) {
    if (Test-Path -LiteralPath $OdtSetup) { Write-Log "Office Deployment Tool trouvé : $OdtSetup" }
    else { Write-Log "Office Deployment Tool introuvable : $OdtSetup (commandes enregistrées utilisées à la place)." 'ATTENTION'; $OdtSetup = $null }
}

if (-not $Simulation -and -not $Force) {
    Write-Host ''
    Write-Host 'ATTENTION : tous les produits Office ci-dessus vont être désinstallés et leurs restes supprimés.' -ForegroundColor Yellow
    Write-Host 'Conservés : profils Outlook, signatures, .pst/.ost, documents, OneDrive, Teams.' -ForegroundColor Yellow
    if (-not $KeepLicenses) { Write-Host 'Les clés de produit en volume seront retirées : notez-les si besoin de réactiver.' -ForegroundColor Yellow }
    $answer = Read-Host 'Tapez OUI pour continuer'
    if ($answer -cne 'OUI') { Write-Log 'Annulé par l''utilisateur.' 'ATTENTION'; exit 2 }
}

if (-not $Simulation) {
    Step 'Point de restauration'
    try {
        Checkpoint-Computer -Description "Avant désinstallation Office $Script:Stamp" -RestorePointType 'APPLICATION_UNINSTALL' -ErrorAction Stop
        Write-Log 'Point de restauration créé.' 'OK'
    } catch {
        Write-Log "Point de restauration impossible ($($_.Exception.Message)). On continue." 'ATTENTION'
    }
}

Step 'Fermeture des applications Office'
Stop-OfficeApps

if (-not $KeepLicenses) {
    Step 'Clés de produit en volume'
    Remove-VolumeKeys
}

if (-not $SkipUninstall) {
    Step 'Désinstallation Click-to-Run'
    if ($c2r.Count -gt 0) {
        if ($OdtSetup) { Uninstall-C2RWithOdt $OdtSetup; if (-not $Simulation) { Wait-C2RIdle } }
        else { Uninstall-C2RWithArp }
    } else { Write-Log 'Aucun produit Click-to-Run.' }

    Step 'Désinstallation MSI'
    Uninstall-Msi
}

Invoke-Cleanup

Step 'Rapport'
$leftC2r = @(Get-C2RProducts)
$leftMsi = @(Get-MsiOfficeProducts)
if ($Simulation) {
    Write-Log 'Simulation terminée : aucune modification. Relancer sans -Simulation pour désinstaller.' 'OK'
    exit 0
}
foreach ($p in $leftC2r + $leftMsi) { Write-Log "Encore enregistré : $($p.DisplayName)" 'ATTENTION' }
foreach ($f in "$env:ProgramFiles\Microsoft Office\root", "${env:ProgramFiles(x86)}\Microsoft Office\root", "$env:CommonProgramFiles\Microsoft Shared\ClickToRun") {
    if (Test-Path -LiteralPath $f) { Write-Log "Dossier encore présent : $f" 'ATTENTION'; $Script:NeedReboot = $true }
}
if ($leftC2r.Count + $leftMsi.Count -gt 0) { $Script:NeedReboot = $true }

Write-Log ("Sauvegardes du registre : {0}" -f $Script:BackupDir)
if ($Script:NeedReboot) {
    Write-Log 'Redémarrage nécessaire. Après redémarrage, relancer avec -SkipUninstall pour finir le nettoyage si des éléments restent.' 'ATTENTION'
} else {
    Write-Log 'Office est entièrement désinstallé. Redémarrer avant toute réinstallation.' 'OK'
}
Write-Log ("Erreurs : {0}" -f $Script:Errors)

if ($Reboot -and ($Script:NeedReboot -or $Script:Errors -eq 0)) {
    Write-Log 'Redémarrage dans 60 secondes (shutdown /a pour annuler).'
    & shutdown.exe /r /t 60 /c "Fin de la désinstallation d'Office" | Out-Null
}

if ($Script:Errors -gt 0) { exit 1 }
if ($Script:NeedReboot) { exit 3010 }
exit 0

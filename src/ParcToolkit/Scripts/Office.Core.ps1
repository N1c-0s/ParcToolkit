#Requires -Version 5.1
<#
    OfficeToolkit.Core.ps1 - moteur des actions de l'application Office Toolkit.
    Chargé par Runner.ps1 sur le poste local ou, via PowerShell à distance, sur un poste du domaine.
    Les messages sortent en lignes « OTK|NIVEAU|texte » lues par l'application.
    Rien n'est supprimé sans sauvegarde : clés exportées puis renommées, dossiers renommés.
#>
$ErrorActionPreference = 'Continue'
$Script:InputQueue = @()
$Script:AllowDelete = $false
# ---------------------------------------------------------------------------
# Configuration
# ---------------------------------------------------------------------------
$Script:Version   = '1.0'
$Script:AppName   = 'Office Toolkit'
$Script:ScriptPath = $PSCommandPath
$Script:Root      = 'C:\OfficeToolkit'
try {
    New-Item -ItemType Directory -Force -Path $Script:Root -ErrorAction Stop | Out-Null
} catch {
    $Script:Root = Join-Path $env:LOCALAPPDATA 'OfficeToolkit'
    New-Item -ItemType Directory -Force -Path $Script:Root | Out-Null
}
$Script:BackupRoot = Join-Path $Script:Root 'Sauvegardes'
New-Item -ItemType Directory -Force -Path $Script:BackupRoot | Out-Null
$Script:LogFile    = Join-Path $Script:Root ('Journal_{0:yyyyMMdd}.log' -f (Get-Date))
$Script:Target     = $null
$Script:LogBox     = $null
$Script:UninstallUrl = 'https://aka.ms/SaRA-officeUninstallFromPC'

$Script:OfficeProcesses = @('OUTLOOK','WINWORD','EXCEL','POWERPNT','MSACCESS','MSPUB','ONENOTE','lync','VISIO','WINPROJ')
$Script:TeamsProcesses  = @('ms-teams','Teams')

# ---------------------------------------------------------------------------
# Journal
# ---------------------------------------------------------------------------
function Write-Log {
    param([string]$Message, [ValidateSet('INFO','OK','ATTENTION','ERREUR')][string]$Level = 'INFO')
    $line = '{0:HH:mm:ss} [{1}] {2}' -f (Get-Date), $Level, $Message
    try { Add-Content -LiteralPath $Script:LogFile -Value $line -Encoding UTF8 } catch { }
    Write-Host ('OTK|{0}|{1}' -f $Level, ($Message -replace "`r?`n", ' / '))
}

function Write-Section {
    param([string]$Title)
    Write-Log ('---- {0} ----' -f $Title)
}

# ---------------------------------------------------------------------------
# Outils généraux
# ---------------------------------------------------------------------------
function Test-IsAdmin {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    return (New-Object Security.Principal.WindowsPrincipal($id)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-CurrentSid {
    return [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
}

function Get-InteractiveUserSid {
    try {
        $name = (Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop).UserName
        if ($name) {
            return (New-Object Security.Principal.NTAccount($name)).Translate([Security.Principal.SecurityIdentifier]).Value
        }
    } catch { }
    return $null
}

function Confirm-Action {
    # La confirmation est demandée par l'application avant le lancement.
    param([string]$Title, [string]$Text)
    return $true
}

function Show-Info {
    param([string]$Text, [string]$Title = $Script:AppName)
    Write-Log $Text 'ATTENTION'
}

function Assert-Target {
    if (-not $Script:Target) {
        Show-Info 'Choisissez d''abord un utilisateur dans la liste en haut de la fenêtre.'
        return $false
    }
    return $true
}

function Assert-Admin {
    param([string]$ActionName)
    if (-not (Test-IsAdmin)) {
        Show-Info ("« {0} » demande des droits administrateur.`n`nUtilisez le bouton « Relancer en administrateur »." -f $ActionName)
        return $false
    }
    return $true
}

function Assert-CurrentUserTarget {
    param([string]$ActionName)
    if (-not (Assert-Target)) { return $false }
    if ($Script:Target.SID -ne (Get-CurrentSid)) {
        Show-Info ("« {0} » s'applique à la session Windows qui exécute l'outil ({1}), pas à {2}.`n`nLancez l'outil sans élévation depuis la session de {2}." -f $ActionName, $env:USERNAME, $Script:Target.Name)
        return $false
    }
    return $true
}

function Get-UserProfiles {
    $list = @()
    $base = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    foreach ($k in Get-ChildItem -LiteralPath $base -ErrorAction SilentlyContinue) {
        $sid = $k.PSChildName
        if ($sid -notmatch '^S-1-5-21-') { continue }
        if ($sid -match '\.bak$') { continue }
        $path = (Get-ItemProperty -LiteralPath $k.PSPath -ErrorAction SilentlyContinue).ProfileImagePath
        if (-not $path -or -not (Test-Path -LiteralPath $path)) { continue }
        $account = $null
        try { $account = (New-Object Security.Principal.SecurityIdentifier($sid)).Translate([Security.Principal.NTAccount]).Value } catch { }
        if (-not $account) { $account = Split-Path -Leaf $path }
        $list += [pscustomobject]@{
            Name    = $account
            Leaf    = Split-Path -Leaf $path
            SID     = $sid
            Path    = $path
            Loaded  = (Test-Path -LiteralPath ("Registry::HKEY_USERS\{0}" -f $sid))
            Display = ''
        }
    }
    foreach ($p in $list) {
        $state = 'registre non chargé'
        if ($p.Loaded) { $state = 'session ouverte' }
        $p.Display = '{0}  ({1})' -f $p.Name, $state
    }
    return $list | Sort-Object Name
}

# Accès au registre de l'utilisateur cible (HKEY_USERS\<SID>, ou ruche chargée temporairement)
function Mount-TargetHive {
    $sid = $Script:Target.SID
    if (Test-Path -LiteralPath ("Registry::HKEY_USERS\{0}" -f $sid)) {
        return [pscustomobject]@{ Ps = "Registry::HKEY_USERS\$sid"; Reg = "HKU\$sid"; Mounted = $false }
    }
    if (-not (Test-IsAdmin)) {
        throw "Le registre de $($Script:Target.Name) n'est pas chargé (session fermée). Relancez l'outil en administrateur, ou ouvrez la session de l'utilisateur."
    }
    $ntuser = Join-Path $Script:Target.Path 'NTUSER.DAT'
    if (-not (Test-Path -LiteralPath $ntuser)) { throw "NTUSER.DAT introuvable : $ntuser" }
    $null = & reg.exe load 'HKU\OTK_TEMP' $ntuser 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Impossible de charger $ntuser (le fichier est peut-être utilisé)." }
    Write-Log "Registre de $($Script:Target.Name) chargé temporairement."
    return [pscustomobject]@{ Ps = 'Registry::HKEY_USERS\OTK_TEMP'; Reg = 'HKU\OTK_TEMP'; Mounted = $true }
}

function Dismount-TargetHive {
    param($Hive)
    if ($Hive -and $Hive.Mounted) {
        [gc]::Collect()
        [gc]::WaitForPendingFinalizers()
        Start-Sleep -Milliseconds 500
        $null = & reg.exe unload 'HKU\OTK_TEMP' 2>&1
        if ($LASTEXITCODE -eq 0) { Write-Log 'Registre temporaire déchargé.' }
        else { Write-Log 'Impossible de décharger HKU\OTK_TEMP : il le sera au prochain redémarrage.' 'ATTENTION' }
    }
}

# ---------------------------------------------------------------------------
# Sauvegardes et restauration
# ---------------------------------------------------------------------------
function New-BackupFolder {
    param([string]$Label)
    $safeUser = ($Script:Target.Leaf -replace '[^\w\.-]', '_')
    $dir = Join-Path $Script:BackupRoot ('{0}_{1:yyyyMMdd_HHmmss}_{2}' -f $safeUser, (Get-Date), $Label)
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    return $dir
}

function Add-ManifestEntry {
    param([string]$BackupDir, [hashtable]$Entry)
    $file = Join-Path $BackupDir 'manifest.json'
    $items = @()
    if (Test-Path -LiteralPath $file) {
        $items = @(Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
    $items += [pscustomobject]$Entry
    ConvertTo-Json -InputObject @($items) -Depth 4 | Set-Content -LiteralPath $file -Encoding UTF8
}

function Backup-RenameRegKey {
    param($Hive, [string]$SubKey, [string]$BackupDir)
    $psPath = '{0}\{1}' -f $Hive.Ps, $SubKey
    if (-not (Test-Path -LiteralPath $psPath)) {
        Write-Log "Clé absente (rien à faire) : HKU\...\$SubKey"
        return
    }
    $leaf   = Split-Path -Leaf $SubKey
    $parent = Split-Path -Parent $SubKey
    $stamp  = '{0:yyyyMMdd_HHmmss}' -f (Get-Date)
    $newName = '{0}.old_{1}' -f $leaf, $stamp
    $regFile = Join-Path $BackupDir ('{0}.reg' -f ($SubKey -replace '[\\ ]', '_'))
    $null = & reg.exe export ('{0}\{1}' -f $Hive.Reg, $SubKey) $regFile /y 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Export impossible de la clé $SubKey : opération annulée." }
    Write-Log "Clé exportée : $regFile"
    Rename-Item -LiteralPath $psPath -NewName $newName -ErrorAction Stop
    Write-Log "Clé renommée : $SubKey -> $newName" 'OK'
    Add-ManifestEntry -BackupDir $BackupDir -Entry @{
        Type = 'Registry'; Sid = $Script:Target.SID; Parent = $parent; Original = $leaf; Renamed = $newName
    }
}

function Backup-RenameFolder {
    param([string]$Path, [string]$BackupDir)
    if (-not (Test-Path -LiteralPath $Path)) {
        Write-Log "Dossier absent (rien à faire) : $Path"
        return
    }
    $leaf    = Split-Path -Leaf $Path
    $parent  = Split-Path -Parent $Path
    $newName = '{0}.old_{1:yyyyMMdd_HHmmss}' -f $leaf, (Get-Date)
    try {
        Rename-Item -LiteralPath $Path -NewName $newName -ErrorAction Stop
    } catch {
        throw "Impossible de renommer $Path (fichier en cours d'utilisation ?). Redémarrez le PC et relancez l'action avant d'ouvrir Office."
    }
    Write-Log "Dossier renommé : $Path -> $newName" 'OK'
    Add-ManifestEntry -BackupDir $BackupDir -Entry @{
        Type = 'Folder'; Sid = $Script:Target.SID; Parent = $parent; Original = $leaf; Renamed = $newName
    }
}

function Restore-LastBackup {
    if (-not (Assert-Target)) { return }
    $safeUser = ($Script:Target.Leaf -replace '[^\w\.-]', '_')
    $last = Get-ChildItem -LiteralPath $Script:BackupRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "$safeUser`_*" -and (Test-Path -LiteralPath (Join-Path $_.FullName 'manifest.json')) } |
        Sort-Object Name -Descending | Select-Object -First 1
    if (-not $last) { Show-Info "Aucune sauvegarde restaurable pour $($Script:Target.Name)."; return }
    $entries = @(Get-Content -LiteralPath (Join-Path $last.FullName 'manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json)
    $desc = ($entries | ForEach-Object { '- {0} : {1}\{2}' -f $_.Type, $_.Parent, $_.Original }) -join "`n"
    if (-not (Confirm-Action 'Restaurer' ("Restaurer la sauvegarde « {0} » ?`n`n{1}`n`nLes éléments recréés depuis seront renommés en .new_<date>, pas supprimés." -f $last.Name, $desc))) { return }
    Stop-OfficeApps
    $hive = $null
    try {
        [array]::Reverse($entries)
        $stamp = '{0:yyyyMMdd_HHmmss}' -f (Get-Date)
        foreach ($e in $entries) {
            if ($e.Type -eq 'Registry') {
                if (-not $hive) { $hive = Mount-TargetHive }
                $parentPs = '{0}\{1}' -f $hive.Ps, $e.Parent
                $orig = '{0}\{1}' -f $parentPs, $e.Original
                $bak  = '{0}\{1}' -f $parentPs, $e.Renamed
            } else {
                $orig = Join-Path $e.Parent $e.Original
                $bak  = Join-Path $e.Parent $e.Renamed
            }
            if (-not (Test-Path -LiteralPath $bak)) { Write-Log "Sauvegarde introuvable : $bak" 'ATTENTION'; continue }
            if (Test-Path -LiteralPath $orig) {
                Rename-Item -LiteralPath $orig -NewName ('{0}.new_{1}' -f $e.Original, $stamp) -ErrorAction Stop
                Write-Log "Élément actuel mis de côté : $($e.Original).new_$stamp"
            }
            Rename-Item -LiteralPath $bak -NewName $e.Original -ErrorAction Stop
            Write-Log "Restauré : $($e.Parent)\$($e.Original)" 'OK'
        }
        Rename-Item -LiteralPath $last.FullName -NewName ($last.Name + '_restaure')
        Write-Log 'Restauration terminée.' 'OK'
    } finally {
        Dismount-TargetHive $hive
    }
}

# ---------------------------------------------------------------------------
# Processus Office
# ---------------------------------------------------------------------------
function Stop-OfficeApps {
    param([switch]$IncludeTeams, [switch]$IncludeOneDrive)
    $names = @($Script:OfficeProcesses)
    if ($IncludeTeams)    { $names += $Script:TeamsProcesses }
    if ($IncludeOneDrive) { $names += 'OneDrive' }
    $procs = Get-Process -Name $names -ErrorAction SilentlyContinue
    if (-not $procs) { Write-Log 'Aucune application Office en cours.'; return }
    foreach ($p in $procs) {
        try {
            Stop-Process -Id $p.Id -Force -ErrorAction Stop
            Write-Log "Processus arrêté : $($p.ProcessName) (PID $($p.Id))"
        } catch {
            Write-Log "Impossible d'arrêter $($p.ProcessName) (PID $($p.Id)) : droits insuffisants ?" 'ATTENTION'
        }
    }
    Start-Sleep -Seconds 2
}

# ---------------------------------------------------------------------------
# Informations Office
# ---------------------------------------------------------------------------
function Get-C2RConfig {
    $k = 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration'
    if (Test-Path -LiteralPath $k) { return Get-ItemProperty -LiteralPath $k }
    return $null
}

function Get-OfficeUninstallEntries {
    $paths = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )
    Get-ItemProperty -Path $paths -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -match '^Microsoft (Office|365)|^Microsoft Outlook|^Microsoft Project|^Microsoft Visio' -and $_.DisplayName -notmatch 'Language Pack|Proofing|Module de langue|Outils de vérification|MUI|Shared|Components' } |
        Select-Object DisplayName, DisplayVersion, PSChildName -Unique
}

function Get-OutlookExe {
    $k = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\OUTLOOK.EXE'
    if (Test-Path -LiteralPath $k) {
        $p = (Get-ItemProperty -LiteralPath $k).'(default)'
        if ($p -and (Test-Path -LiteralPath $p)) { return $p }
    }
    foreach ($c in @("$env:ProgramFiles\Microsoft Office\root\Office16\OUTLOOK.EXE", "${env:ProgramFiles(x86)}\Microsoft Office\root\Office16\OUTLOOK.EXE")) {
        if (Test-Path -LiteralPath $c) { return $c }
    }
    return $null
}

function Find-OfficeFile {
    param([string]$FileName)
    $dirs = @(
        "$env:ProgramFiles\Microsoft Office\root\Office16",
        "${env:ProgramFiles(x86)}\Microsoft Office\root\Office16",
        "$env:ProgramFiles\Microsoft Office\Office16",
        "${env:ProgramFiles(x86)}\Microsoft Office\Office16"
    )
    foreach ($d in $dirs) {
        $f = Join-Path $d $FileName
        if (Test-Path -LiteralPath $f) { return $f }
    }
    return $null
}

function Get-TargetPaths {
    $p = $Script:Target.Path
    return [pscustomobject]@{
        LocalOutlook    = Join-Path $p 'AppData\Local\Microsoft\Outlook'
        RoamingOutlook  = Join-Path $p 'AppData\Roaming\Microsoft\Outlook'
        Signatures      = Join-Path $p 'AppData\Roaming\Microsoft\Signatures'
        OneAuth         = Join-Path $p 'AppData\Local\Microsoft\OneAuth'
        IdentityCache   = Join-Path $p 'AppData\Local\Microsoft\IdentityCache'
        Licenses        = Join-Path $p 'AppData\Local\Microsoft\Office\Licenses'
        TeamsNewCache   = Join-Path $p 'AppData\Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams'
        TeamsClassic    = Join-Path $p 'AppData\Roaming\Microsoft\Teams'
        OneDriveLocal   = Join-Path $p 'AppData\Local\Microsoft\OneDrive\OneDrive.exe'
        OutlookFilesDoc = Join-Path $p 'Documents\Fichiers Outlook'
        OutlookFilesEn  = Join-Path $p 'Documents\Outlook Files'
    }
}

# ---------------------------------------------------------------------------
# DIAGNOSTIC
# ---------------------------------------------------------------------------
function Invoke-Diagnostic {
    if (-not (Assert-Target)) { return }
    Write-Section "Diagnostic du poste $env:COMPUTERNAME pour $($Script:Target.Name)"
    $warnings = @()

    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    if ($os) { Write-Log ('Windows : {0} (build {1})' -f $os.Caption, $os.BuildNumber) }
    Write-Log ('Outil lancé par : {0}  |  administrateur : {1}' -f $env:USERNAME, (Test-IsAdmin))

    $disk = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='C:'" -ErrorAction SilentlyContinue
    if ($disk) {
        $freeGb = [math]::Round($disk.FreeSpace / 1GB, 1)
        Write-Log "Espace libre sur C: : $freeGb Go"
        if ($freeGb -lt 5) { $warnings += "Moins de 5 Go libres sur C: ($freeGb Go) : Outlook et les mises à jour peuvent échouer." }
    }

    $c2r = Get-C2RConfig
    if ($c2r) {
        Write-Log ('Office Click-to-Run : {0} | version {1} | {2}' -f $c2r.ProductReleaseIds, $c2r.VersionToReport, $c2r.Platform)
        if ($c2r.CDNBaseUrl) { Write-Log ('Canal de mise à jour (CDN) : {0}' -f $c2r.CDNBaseUrl) }
        if ($c2r.ProductReleaseIds -match '2016|2019') {
            $warnings += 'Office 2016/2019 : plus pris en charge depuis le 14 octobre 2025, ni pour se connecter à Microsoft 365. Prévoir une migration vers Microsoft 365 Apps.'
        }
    } else {
        Write-Log 'Aucune installation Office Click-to-Run détectée.' 'ATTENTION'
    }

    $entries = @(Get-OfficeUninstallEntries)
    foreach ($e in $entries) { Write-Log ('Installé : {0} {1}' -f $e.DisplayName, $e.DisplayVersion) }
    $majors = @($entries | ForEach-Object { if ($_.DisplayVersion) { ($_.DisplayVersion -split '\.')[0] } } | Sort-Object -Unique)
    if ($majors.Count -gt 1) {
        $warnings += ('Plusieurs versions majeures d''Office installées ({0}) : risque de conflit (Outlook notamment).' -f ($majors -join ', '))
    }

    $hive = $null
    try {
        $hive = Mount-TargetHive
        $ol = '{0}\Software\Microsoft\Office\16.0\Outlook' -f $hive.Ps
        if (Test-Path -LiteralPath $ol) {
            $def = (Get-ItemProperty -LiteralPath $ol -ErrorAction SilentlyContinue).DefaultProfile
            $profiles = @(Get-ChildItem -LiteralPath (Join-Path $ol 'Profiles') -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName })
            Write-Log ('Profils Outlook : {0}  |  profil par défaut : {1}' -f ($profiles -join ', '), $def)
            if ($profiles.Count -eq 0) { $warnings += 'Aucun profil Outlook : Outlook proposera d''en créer un.' }
        } else {
            Write-Log 'Pas de configuration Outlook 16.0 pour cet utilisateur.'
        }
        if (Test-Path -LiteralPath ('{0}\Software\Microsoft\Office\15.0' -f $hive.Ps)) {
            Write-Log 'Clé Office 15.0 (Office 2013) présente dans le registre utilisateur.' 'ATTENTION'
        }
    } catch {
        Write-Log $_.Exception.Message 'ATTENTION'
    } finally {
        Dismount-TargetHive $hive
    }

    $tp = Get-TargetPaths
    foreach ($dir in @($tp.LocalOutlook, $tp.OutlookFilesDoc, $tp.OutlookFilesEn)) {
        if (Test-Path -LiteralPath $dir) {
            Get-ChildItem -LiteralPath $dir -Include '*.ost','*.pst' -File -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
                $gb = [math]::Round($_.Length / 1GB, 2)
                Write-Log ('Fichier de données : {0} ({1} Go)' -f $_.FullName, $gb)
                if ($_.Extension -eq '.pst' -and $gb -gt 40) { $warnings += "PST de plus de 40 Go : $($_.Name)" }
                if ($_.FullName -match 'OneDrive') { $warnings += "Fichier de données dans un dossier OneDrive : $($_.FullName)" }
            }
        }
    }

    $running = @(Get-Process -Name ($Script:OfficeProcesses + $Script:TeamsProcesses) -ErrorAction SilentlyContinue)
    if ($running.Count -gt 0) {
        Write-Log ('Applications ouvertes : {0}' -f (($running | ForEach-Object { $_.ProcessName } | Sort-Object -Unique) -join ', '))
    }
    if (Test-Path -LiteralPath (Split-Path -Parent $tp.TeamsNewCache)) { Write-Log 'Nouveau Teams : présent.' }
    if (Test-Path -LiteralPath $tp.TeamsClassic) { Write-Log 'Ancien Teams (classique) : dossier présent.' }

    if ($warnings.Count -eq 0) {
        Write-Log 'Aucun point d''alerte détecté.' 'OK'
    } else {
        foreach ($w in $warnings) { Write-Log $w 'ATTENTION' }
    }
    Write-Log 'Diagnostic terminé.' 'OK'
}

# ---------------------------------------------------------------------------
# OUTLOOK
# ---------------------------------------------------------------------------
function Reset-OutlookConfig {
    if (-not (Assert-Target)) { return }
    $tp = Get-TargetPaths
    $msg = "Réinitialiser complètement la configuration Outlook de $($Script:Target.Name) ?`n`n" +
           "- Fermeture des applications Office`n" +
           "- Export puis renommage de la clé HKU\<SID>\Software\Microsoft\Office\16.0\Outlook`n" +
           "- Renommage de :`n  $($tp.LocalOutlook)`n  $($tp.RoamingOutlook)`n`n" +
           "Le courrier sur le serveur et les signatures ne sont pas touchés. Les fichiers .pst restent dans le dossier Outlook.old.`n" +
           "Il faudra recréer le profil au prochain lancement d'Outlook."
    if (-not (Confirm-Action 'Réinitialiser Outlook' $msg)) { return }
    Write-Section "Réinitialisation Outlook pour $($Script:Target.Name)"
    Stop-OfficeApps
    $backup = New-BackupFolder 'Outlook'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        Backup-RenameRegKey -Hive $hive -SubKey 'Software\Microsoft\Office\16.0\Outlook' -BackupDir $backup
    } finally {
        Dismount-TargetHive $hive
    }
    Backup-RenameFolder -Path $tp.LocalOutlook   -BackupDir $backup
    Backup-RenameFolder -Path $tp.RoamingOutlook -BackupDir $backup
    Write-Log "Sauvegarde : $backup"
    Write-Log 'Terminé. Dans la session de l''utilisateur : lancer Outlook, créer le profil, puis ouvrir, fermer et rouvrir pour vérifier.' 'OK'
}

function Start-OutlookWithSwitch {
    param([string]$Switch, [string]$Label)
    if (-not (Assert-CurrentUserTarget $Label)) { return }
    $exe = Get-OutlookExe
    if (-not $exe) { Write-Log 'OUTLOOK.EXE introuvable.' 'ERREUR'; return }
    Stop-OfficeApps
    Write-Log "Lancement : `"$exe`" $Switch"
    Start-Process -FilePath $exe -ArgumentList $Switch
}

function Open-MailControlPanel {
    # « control mlcfg32.cpl » échoue souvent avec Office 32 bits sur Windows 64 bits :
    # on lance l'applet MLCFG32.CPL d'Office avec le rundll32 de la même architecture.
    $pf86 = ${env:ProgramFiles(x86)}
    $candidates = @(
        @{ Cpl = "$pf86\Microsoft Office\root\Office16\MLCFG32.CPL"; X86 = $true },
        @{ Cpl = "$env:ProgramFiles\Microsoft Office\root\Office16\MLCFG32.CPL"; X86 = $false },
        @{ Cpl = "$pf86\Microsoft Office\Office16\MLCFG32.CPL"; X86 = $true },
        @{ Cpl = "$env:ProgramFiles\Microsoft Office\Office16\MLCFG32.CPL"; X86 = $false }
    )
    foreach ($c in $candidates) {
        if ($pf86 -and (Test-Path -LiteralPath $c.Cpl)) {
            $sys = if ($c.X86 -and [Environment]::Is64BitOperatingSystem) { Join-Path $env:SystemRoot 'SysWOW64' } else { Join-Path $env:SystemRoot 'System32' }
            Start-Process -FilePath (Join-Path $sys 'rundll32.exe') -ArgumentList ('shell32.dll,Control_RunDLL "{0}"' -f $c.Cpl)
            Write-Log "Panneau Courrier ouvert ($($c.Cpl))." 'OK'
            return
        }
    }
    Write-Log 'MLCFG32.CPL introuvable dans les dossiers Office : tentative avec control mlcfg32.cpl.' 'ATTENTION'
    Start-Process -FilePath 'control.exe' -ArgumentList 'mlcfg32.cpl'
}

function Start-ScanPst {
    $exe = Find-OfficeFile 'SCANPST.EXE'
    if (-not $exe) { Write-Log 'SCANPST.EXE introuvable.' 'ERREUR'; return }
    Stop-OfficeApps
    Write-Log "Lancement de $exe"
    Start-Process -FilePath $exe
}

function Show-OutlookAddins {
    if (-not (Assert-Target)) { return }
    Write-Section 'Compléments Outlook (LoadBehavior 3 = chargé au démarrage, 2 = désactivé)'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        $roots = @(
            @{ Scope = 'Utilisateur';   Path = '{0}\Software\Microsoft\Office\Outlook\Addins' -f $hive.Ps },
            @{ Scope = 'Machine';       Path = 'HKLM:\SOFTWARE\Microsoft\Office\Outlook\Addins' },
            @{ Scope = 'Machine (x86)'; Path = 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Office\Outlook\Addins' },
            @{ Scope = 'Machine (C2R)'; Path = 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\REGISTRY\MACHINE\Software\Microsoft\Office\Outlook\Addins' }
        )
        $found = 0
        foreach ($r in $roots) {
            foreach ($a in Get-ChildItem -LiteralPath $r.Path -ErrorAction SilentlyContinue) {
                $p = Get-ItemProperty -LiteralPath $a.PSPath -ErrorAction SilentlyContinue
                Write-Log ('[{0}] {1}  |  {2}  |  LoadBehavior={3}' -f $r.Scope, $a.PSChildName, $p.FriendlyName, $p.LoadBehavior)
                $found++
            }
        }
        if ($found -eq 0) { Write-Log 'Aucun complément COM trouvé.' }
        Write-Log 'Pour en désactiver un : Outlook > Fichier > Options > Compléments > Gérer : Compléments COM.'
    } catch {
        Write-Log $_.Exception.Message 'ERREUR'
    } finally {
        Dismount-TargetHive $hive
    }
}

function Show-OutlookDataFiles {
    if (-not (Assert-Target)) { return }
    Write-Section 'Fichiers de données Outlook'
    $tp = Get-TargetPaths
    $n = 0
    foreach ($dir in @($tp.LocalOutlook, $tp.OutlookFilesDoc, $tp.OutlookFilesEn)) {
        if (-not (Test-Path -LiteralPath $dir)) { continue }
        Get-ChildItem -LiteralPath $dir -Include '*.ost','*.pst' -File -Recurse -ErrorAction SilentlyContinue | ForEach-Object {
            Write-Log ('{0}  ({1} Go, modifié le {2:dd/MM/yyyy HH:mm})' -f $_.FullName, [math]::Round($_.Length / 1GB, 2), $_.LastWriteTime)
            $n++
        }
    }
    if ($n -eq 0) { Write-Log 'Aucun fichier .ost/.pst trouvé dans les emplacements habituels.' }
    Write-Log 'Rappel : un .ost se recrée depuis le serveur ; un .pst ne doit jamais être supprimé.'
}

# ---------------------------------------------------------------------------
# CONNEXION ET LICENCES
# ---------------------------------------------------------------------------
function Clear-M365Identity {
    if (-not (Assert-Target)) { return }
    $tp = Get-TargetPaths
    $msg = "Nettoyer le cache d'identité Microsoft 365 de $($Script:Target.Name) ?`n`n" +
           "- Fermeture d'Office et de Teams`n" +
           "- Export puis renommage de HKU\<SID>\Software\Microsoft\Office\16.0\Common\Identity`n" +
           "- Renommage de :`n  $($tp.OneAuth)`n  $($tp.IdentityCache)`n" +
           "- Suppression des identifiants Office/Teams du Gestionnaire d'identification (seulement si l'outil tourne dans la session de l'utilisateur)`n`n" +
           "L'utilisateur devra se reconnecter à Office, Teams et OneDrive."
    if (-not (Confirm-Action 'Nettoyer les identifiants' $msg)) { return }
    Write-Section "Nettoyage des identifiants pour $($Script:Target.Name)"
    Stop-OfficeApps -IncludeTeams
    $backup = New-BackupFolder 'Identite'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        Backup-RenameRegKey -Hive $hive -SubKey 'Software\Microsoft\Office\16.0\Common\Identity' -BackupDir $backup
    } finally {
        Dismount-TargetHive $hive
    }
    Backup-RenameFolder -Path $tp.OneAuth       -BackupDir $backup
    Backup-RenameFolder -Path $tp.IdentityCache -BackupDir $backup

    if ($Script:Target.SID -eq (Get-CurrentSid)) {
        $targets = @()
        foreach ($line in (& cmdkey.exe /list 2>$null)) {
            if ($line -match '^\s*(Target|Cible)\s*:\s*(.+)$') {
                $t = $Matches[2].Trim()
                if ($t -match 'MicrosoftOffice|OneAuth|msteams|Microsoft_OC|ADAL|AAD') { $targets += $t }
            }
        }
        foreach ($t in $targets) {
            $name = $t -replace '^.*?target=', ''
            $null = & cmdkey.exe /delete:$name 2>&1
            if ($LASTEXITCODE -eq 0) { Write-Log "Identifiant supprimé : $name" 'OK' }
            else { Write-Log "Identifiant non supprimé : $name" 'ATTENTION' }
        }
        if ($targets.Count -eq 0) { Write-Log 'Aucun identifiant Office/Teams dans le Gestionnaire d''identification.' }
    } else {
        Write-Log 'Gestionnaire d''identification non traité : relancer cette action depuis la session de l''utilisateur, sans élévation.' 'ATTENTION'
    }
    Write-Log "Sauvegarde : $backup"
    Write-Log 'Terminé. Redémarrer le PC, puis reconnecter l''utilisateur à Office.' 'OK'
}

function Reset-M365Licensing {
    if (-not (Assert-Target)) { return }
    $tp = Get-TargetPaths
    $msg = "Réinitialiser l'état des licences Microsoft 365 de $($Script:Target.Name) ?`n`n" +
           "- Export puis renommage de HKU\<SID>\Software\Microsoft\Office\16.0\Common\Licensing`n" +
           "- Renommage de $($tp.Licenses)`n`n" +
           "À utiliser pour « Produit sans licence », « Votre compte ne permet pas de modifier… » ou après un changement de licence. L'utilisateur devra se reconnecter."
    if (-not (Confirm-Action 'Réinitialiser les licences' $msg)) { return }
    Write-Section "Réinitialisation des licences pour $($Script:Target.Name)"
    Stop-OfficeApps
    $backup = New-BackupFolder 'Licences'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        Backup-RenameRegKey -Hive $hive -SubKey 'Software\Microsoft\Office\16.0\Common\Licensing' -BackupDir $backup
    } finally {
        Dismount-TargetHive $hive
    }
    Backup-RenameFolder -Path $tp.Licenses -BackupDir $backup
    Write-Log "Sauvegarde : $backup"
    Write-Log 'Terminé. Ouvrir Word, se connecter avec le compte Microsoft 365, puis vérifier Fichier > Compte.' 'OK'
}

function Show-LicenseStatus {
    Write-Section 'État des licences Office'
    $c2r = Get-C2RConfig
    if ($c2r) { Write-Log ('Produits installés : {0}' -f $c2r.ProductReleaseIds) }
    $ospp = Find-OfficeFile 'OSPP.VBS'
    if ($ospp) {
        Write-Log "Exécution de OSPP.VBS /dstatus (quelques secondes)..."
        $out = & cscript.exe //nologo $ospp /dstatus 2>&1
        foreach ($l in $out) {
            if ($l -match 'LICENSE NAME|LICENSE STATUS|LICENSE DESCRIPTION|Last 5 characters|ERROR|REMAINING|KMS machine name|NOM DE LA LICENCE|ÉTAT DE LA LICENCE') { Write-Log ([string]$l).Trim() }
        }
    } else {
        Write-Log 'OSPP.VBS introuvable (normal pour Microsoft 365 : la licence suit le compte connecté, voir Fichier > Compte).'
    }
}

function Show-WorkAccounts {
    Write-Section 'Comptes professionnels et jonction (dsregcmd /status)'
    $out = & dsregcmd.exe /status 2>&1
    foreach ($l in $out) {
        if ($l -match 'AzureAdJoined|DomainJoined|WorkplaceJoined|EnterpriseJoined|TenantName|DomainName|AzureAdPrt |WorkplaceTenantName|Executing Account Name') {
            Write-Log ([string]$l).Trim()
        }
    }
    Write-Log 'Ces informations concernent le compte qui exécute l''outil. Un autre compte du même tenant déjà connecté explique le message « Un autre compte de votre organisation est déjà connecté sur cet ordinateur ».'
}

# ---------------------------------------------------------------------------
# INSTALLATION ET RÉPARATION
# ---------------------------------------------------------------------------
function Show-OfficeInstalls {
    Write-Section 'Installations Office'
    $c2r = Get-C2RConfig
    if ($c2r) {
        Write-Log ('Click-to-Run : {0}' -f $c2r.ProductReleaseIds)
        Write-Log ('Version : {0} | plateforme : {1} | langue : {2}' -f $c2r.VersionToReport, $c2r.Platform, $c2r.ClientCulture)
        if ($c2r.UpdateChannel) { Write-Log ('Canal : {0}' -f $c2r.UpdateChannel) }
        if ($c2r.UpdatesEnabled) { Write-Log ('Mises à jour activées : {0}' -f $c2r.UpdatesEnabled) }
    }
    $entries = @(Get-OfficeUninstallEntries)
    foreach ($e in $entries) { Write-Log ('{0}  {1}' -f $e.DisplayName, $e.DisplayVersion) }
    $majors = @($entries | ForEach-Object { if ($_.DisplayVersion) { ($_.DisplayVersion -split '\.')[0] } } | Sort-Object -Unique)
    if ($majors.Count -gt 1) { Write-Log ('Versions majeures multiples : {0}. Désinstaller l''ancienne version.' -f ($majors -join ', ')) 'ATTENTION' }
    if ($entries.Count -eq 0 -and -not $c2r) { Write-Log 'Aucune installation Office détectée.' 'ATTENTION' }
}

function Start-OfficeRepair {
    param([ValidateSet('QuickRepair','FullRepair')][string]$Type)
    if (-not (Assert-Admin 'Réparation Office')) { return }
    $exe = Join-Path $env:CommonProgramFiles 'Microsoft Shared\ClickToRun\OfficeClickToRun.exe'
    if (-not (Test-Path -LiteralPath $exe)) { Write-Log "OfficeClickToRun.exe introuvable : Office n'est pas une installation Click-to-Run." 'ERREUR'; return }
    $c2r = Get-C2RConfig
    $platform = 'x64'
    if ($c2r -and $c2r.Platform) { $platform = $c2r.Platform }
    $culture = 'fr-fr'
    if ($c2r -and $c2r.ClientCulture) { $culture = $c2r.ClientCulture }
    if ($Type -eq 'QuickRepair') {
        $msg = "Lancer une réparation rapide d'Office ?`n`nHors ligne, quelques minutes. Les applications Office seront fermées."
    } else {
        $msg = "Lancer une réparation EN LIGNE d'Office ?`n`nOffice est désinstallé puis réinstallé depuis Internet (30 min à 1 h, connexion requise). Les applications Office seront fermées. À faire si la réparation rapide n'a pas suffi."
    }
    if (-not (Confirm-Action 'Réparer Office' $msg)) { return }
    $arguments = 'scenario=Repair platform={0} culture={1} forceappshutdown=True RepairType={2} DisplayLevel=True' -f $platform, $culture, $Type
    Write-Log "Lancement : `"$exe`" $arguments"
    Start-Process -FilePath $exe -ArgumentList $arguments
    Write-Log 'Réparation lancée : suivre la fenêtre Office.' 'OK'
}

function Start-OfficeUpdate {
    if (-not (Assert-Admin 'Mise à jour Office')) { return }
    $exe = Join-Path $env:CommonProgramFiles 'Microsoft Shared\ClickToRun\OfficeC2RClient.exe'
    if (-not (Test-Path -LiteralPath $exe)) { Write-Log 'OfficeC2RClient.exe introuvable.' 'ERREUR'; return }
    if (-not (Confirm-Action 'Mettre à jour Office' "Rechercher et installer les mises à jour Office maintenant ?`n`nLes applications Office seront fermées.")) { return }
    $arguments = '/update user displaylevel=True forceappshutdown=True'
    Write-Log "Lancement : `"$exe`" $arguments"
    Start-Process -FilePath $exe -ArgumentList $arguments
    Write-Log 'Mise à jour lancée.' 'OK'
}





# ---------------------------------------------------------------------------
# TEAMS ET ONEDRIVE
# ---------------------------------------------------------------------------
function Clear-TeamsCache {
    if (-not (Assert-Target)) { return }
    $tp = Get-TargetPaths
    $msg = "Vider le cache Teams de $($Script:Target.Name) ?`n`n- Fermeture de Teams`n- Renommage de :`n  $($tp.TeamsNewCache)`n  $($tp.TeamsClassic) (ancien Teams, s'il existe)`n`nTeams reconstruit son cache au prochain démarrage (plus long que d'habitude)."
    if (-not (Confirm-Action 'Cache Teams' $msg)) { return }
    Write-Section "Cache Teams pour $($Script:Target.Name)"
    $procs = Get-Process -Name $Script:TeamsProcesses -ErrorAction SilentlyContinue
    foreach ($p in $procs) { try { Stop-Process -Id $p.Id -Force -ErrorAction Stop; Write-Log "Arrêté : $($p.ProcessName)" } catch { Write-Log "Impossible d'arrêter $($p.ProcessName)" 'ATTENTION' } }
    Start-Sleep -Seconds 2
    $backup = New-BackupFolder 'Teams'
    Backup-RenameFolder -Path $tp.TeamsNewCache -BackupDir $backup
    Backup-RenameFolder -Path $tp.TeamsClassic  -BackupDir $backup
    Write-Log 'Terminé. Relancer Teams. Les anciens dossiers *.old_* pourront être supprimés après vérification.' 'OK'
}

function Reset-TeamsApp {
    if (-not (Assert-CurrentUserTarget 'Réinitialiser l''application Teams')) { return }
    if (-not (Confirm-Action 'Réinitialiser Teams' "Réinitialiser l'application Teams (équivalent de Paramètres > Applications > Teams > Réinitialiser) ?`n`nL'utilisateur devra se reconnecter.")) { return }
    Write-Section 'Réinitialisation de l''application Teams'
    $pkg = Get-AppxPackage -Name 'MSTeams' -ErrorAction SilentlyContinue
    if (-not $pkg) { Write-Log 'Nouveau Teams (MSTeams) non installé pour cet utilisateur.' 'ATTENTION'; return }
    foreach ($p in (Get-Process -Name $Script:TeamsProcesses -ErrorAction SilentlyContinue)) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    try {
        $pkg | Reset-AppxPackage -ErrorAction Stop
        Write-Log 'Teams réinitialisé.' 'OK'
    } catch {
        Write-Log "Reset-AppxPackage indisponible ou en échec : $($_.Exception.Message). Utiliser Paramètres > Applications > Microsoft Teams > Options avancées > Réinitialiser." 'ATTENTION'
        Start-Process 'ms-settings:appsfeatures'
    }
}

function Reset-OneDrive {
    if (-not (Assert-CurrentUserTarget 'Réinitialiser OneDrive')) { return }
    $tp = Get-TargetPaths
    $exe = $null
    foreach ($c in @($tp.OneDriveLocal, "$env:ProgramFiles\Microsoft OneDrive\OneDrive.exe", "${env:ProgramFiles(x86)}\Microsoft OneDrive\OneDrive.exe")) {
        if (Test-Path -LiteralPath $c) { $exe = $c; break }
    }
    if (-not $exe) { Write-Log 'OneDrive.exe introuvable.' 'ERREUR'; return }
    $msg = "Réinitialiser OneDrive ?`n`nLes fichiers ne sont pas supprimés : OneDrive se déconnecte puis resynchronise tout (peut être long). Les bibliothèques SharePoint synchronisées devront peut-être être resynchronisées."
    if (-not (Confirm-Action 'Réinitialiser OneDrive' $msg)) { return }
    Write-Section 'Réinitialisation de OneDrive'
    Write-Log "Lancement : `"$exe`" /reset"
    Start-Process -FilePath $exe -ArgumentList '/reset'
    Start-Sleep -Seconds 15
    if (-not (Get-Process -Name 'OneDrive' -ErrorAction SilentlyContinue)) {
        Start-Process -FilePath $exe
        Write-Log 'OneDrive relancé.'
    }
    Write-Log 'Terminé. Vérifier l''icône OneDrive dans la barre des tâches.' 'OK'
}


# ---------------------------------------------------------------------------
# FICHIERS ET WEBDAV (Voltn / NetExplorer, NAS, autres serveurs WebDAV)
# ---------------------------------------------------------------------------
$Script:WebClientParams = 'HKLM:\SYSTEM\CurrentControlSet\Services\WebClient\Parameters'
$Script:FileIoPolicy    = 'Software\Policies\Microsoft\Office\16.0\Common\FileIO'

function Show-WebDavDiagnostic {
    if (-not (Assert-Target)) { return }
    Write-Section 'Diagnostic WebDAV'
    $svc = Get-Service -Name 'WebClient' -ErrorAction SilentlyContinue
    if ($svc) {
        $start = (Get-CimInstance Win32_Service -Filter "Name='WebClient'" -ErrorAction SilentlyContinue).StartMode
        Write-Log ('Service WebClient : {0} (démarrage : {1})' -f $svc.Status, $start)
        if ($svc.Status -ne 'Running') { Write-Log 'WebClient arrêté : les lecteurs WebDAV ne fonctionnent pas.' 'ATTENTION' }
    } else {
        Write-Log 'Service WebClient absent (fonctionnalité WebDAV non installée sur ce Windows).' 'ATTENTION'
    }
    $par = Get-ItemProperty -LiteralPath $Script:WebClientParams -ErrorAction SilentlyContinue
    if ($par) {
        $raw = $par.FileSizeLimitInBytes
        if ($null -eq $raw) { $raw = 50000000 }
        $lim = [uint32]([int64]$raw -band 0xFFFFFFFFL)
        Write-Log ('Taille maximale d''un fichier WebDAV : {0:N0} octets ({1} Mo)' -f $lim, [math]::Round($lim / 1MB))
        if ($lim -le 50000000) { Write-Log 'Limite par défaut (environ 50 Mo) : les gros classeurs échouent sans message clair.' 'ATTENTION' }
        Write-Log ('BasicAuthLevel : {0} (2 = autorisé en HTTP et HTTPS, 1 = HTTPS seulement)' -f $par.BasicAuthLevel)
    }
    $drives = @(Get-CimInstance Win32_NetworkConnection -ErrorAction SilentlyContinue)
    foreach ($d in $drives) { Write-Log ('Lecteur réseau : {0}  ->  {1}  ({2})' -f $d.LocalName, $d.RemoteName, $d.ConnectionState) }
    if ($drives.Count -eq 0) { Write-Log 'Aucun lecteur réseau monté pour le compte qui exécute l''outil.' }
    $uninst = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', ('Registry::HKEY_USERS\{0}\Software\Microsoft\Windows\CurrentVersion\Uninstall\*' -f $Script:Target.SID))
    $voltn = @(Get-ItemProperty -Path $uninst -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'NetExplorer|Voltn' })
    if ($voltn.Count -gt 0) { foreach ($v in $voltn) { Write-Log ('Client Voltn/NetExplorer : {0} {1}' -f $v.DisplayName, $v.DisplayVersion) } }
    else { Write-Log 'Aucun client Voltn / NetExplorer Drive détecté (lecteur monté avec NET USE ?).' }
    $hive = $null
    try {
        $hive = Mount-TargetHive
        $fio = Get-ItemProperty -LiteralPath ('{0}\{1}' -f $hive.Ps, $Script:FileIoPolicy) -ErrorAction SilentlyContinue
        if ($fio) { Write-Log ('Cache Office de {0} : AgeOutPolicy={1} jour(s), DisableLongTermCaching={2}' -f $Script:Target.Name, $fio.AgeOutPolicy, $fio.DisableLongTermCaching) }
        else { Write-Log "Cache Office de $($Script:Target.Name) : réglages par défaut (fichiers gardés 14 jours)." }
    } catch { Write-Log $_.Exception.Message 'ATTENTION' } finally { Dismount-TargetHive $hive }
    $cache = Join-Path $Script:Target.Path 'AppData\Local\Microsoft\Office\16.0\OfficeFileCache'
    if (Test-Path -LiteralPath $cache) {
        $size = (Get-ChildItem -LiteralPath $cache -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum
        Write-Log ('Taille du cache Office (OfficeFileCache) : {0} Mo' -f [math]::Round($size / 1MB))
    }
}

function Clear-OfficeTempCache {
    if (-not (Assert-Target)) { return }
    $p = $Script:Target.Path
    $officeCache = Join-Path $p 'AppData\Local\Microsoft\Office\16.0\OfficeFileCache'
    $mso   = Join-Path $p 'AppData\Local\Microsoft\Windows\INetCache\Content.MSO'
    $word  = Join-Path $p 'AppData\Local\Microsoft\Windows\INetCache\Content.Word'
    $temp  = Join-Path $p 'AppData\Local\Temp'
    $msg = "Vider les caches et fichiers temporaires Office de $($Script:Target.Name) ?`n`n" +
           "- Fermeture des applications Office`n" +
           "- Cache Office (OfficeFileCache) : RENOMMÉ en .old, pas supprimé`n" +
           "- Content.MSO et Content.Word : contenu supprimé`n" +
           "- Dossier Temp : fichiers Office temporaires (*.tmp, Excel*, Word*, ~*) de plus d'un jour supprimés`n`n" +
           "IMPORTANT : si l'utilisateur a des fichiers en attente d'envoi vers le serveur (enregistrement non terminé), faites d'abord Fichier > Ouvrir pour les rouvrir et les enregistrer."
    if (-not (Confirm-Action 'Caches Office' $msg)) { return }
    Write-Section "Caches et fichiers temporaires Office pour $($Script:Target.Name)"
    Stop-OfficeApps
    $backup = New-BackupFolder 'CacheOffice'
    Backup-RenameFolder -Path $officeCache -BackupDir $backup
    $n = 0
    foreach ($d in @($mso, $word)) {
        if (Test-Path -LiteralPath $d) {
            foreach ($i in Get-ChildItem -LiteralPath $d -Force -ErrorAction SilentlyContinue) {
                try { Remove-Item -LiteralPath $i.FullName -Recurse -Force -ErrorAction Stop; $n++ } catch { }
            }
        }
    }
    Write-Log "Content.MSO / Content.Word : $n élément(s) supprimé(s)." 'OK'
    $n = 0
    if (Test-Path -LiteralPath $temp) {
        $limit = (Get-Date).AddDays(-1)
        $items = Get-ChildItem -LiteralPath $temp -Force -ErrorAction SilentlyContinue |
            Where-Object { $_.LastWriteTime -lt $limit -and ($_.Name -like '*.tmp' -or $_.Name -like '~*' -or $_.Name -like 'Excel*' -or $_.Name -like 'Word*' -or $_.Name -like 'Outlook Logging' -or $_.Name -like '*.xlsx' -or $_.Name -like '*.xls') }
        foreach ($i in $items) {
            try { Remove-Item -LiteralPath $i.FullName -Recurse -Force -ErrorAction Stop; $n++ } catch { }
        }
    }
    Write-Log "Temp : $n élément(s) Office supprimé(s) (les fichiers en cours d'utilisation sont ignorés)." 'OK'
    Write-Log "Sauvegarde du cache Office : $backup" 'OK'
}

function Set-OfficeCachePolicy {
    if (-not (Assert-Target)) { return }
    $msg = "Appliquer à $($Script:Target.Name) les réglages de cache recommandés pour les lecteurs WebDAV (recommandation Voltn / NetExplorer) ?`n`n" +
           "- Garder les fichiers 2 jours dans le cache Office (AgeOutPolicy = 2)`n" +
           "- Supprimer les fichiers du cache à leur fermeture (DisableLongTermCaching = 1)`n`n" +
           "Écrit dans HKU\<SID>\$($Script:FileIoPolicy) (la clé est exportée avant). Une stratégie de groupe peut écraser ces valeurs."
    if (-not (Confirm-Action 'Réglages du cache Office' $msg)) { return }
    Write-Section "Réglages du cache Office pour $($Script:Target.Name)"
    $backup = New-BackupFolder 'PolitiqueCache'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        $key = '{0}\{1}' -f $hive.Ps, $Script:FileIoPolicy
        if (Test-Path -LiteralPath $key) {
            $null = & reg.exe export ('{0}\{1}' -f $hive.Reg, $Script:FileIoPolicy) (Join-Path $backup 'FileIO.reg') /y 2>&1
            Write-Log "Valeurs actuelles exportées : $backup\FileIO.reg"
        }
        New-Item -Path $key -Force | Out-Null
        New-ItemProperty -LiteralPath $key -Name 'AgeOutPolicy' -PropertyType DWord -Value 2 -Force | Out-Null
        New-ItemProperty -LiteralPath $key -Name 'DisableLongTermCaching' -PropertyType DWord -Value 1 -Force | Out-Null
        Write-Log 'AgeOutPolicy = 2 et DisableLongTermCaching = 1 appliqués.' 'OK'
    } finally { Dismount-TargetHive $hive }
    Write-Log 'Effet au prochain lancement d''Office.' 'OK'
}

function Restart-WebClientService {
    if (-not (Assert-Admin 'Redémarrer WebClient')) { return }
    if (-not (Confirm-Action 'Service WebClient' "Redémarrer le service WebClient (WebDAV) ?`n`nLes lecteurs WebDAV sont coupés quelques secondes : fermez d'abord les fichiers ouverts depuis ces lecteurs.")) { return }
    Write-Section 'Redémarrage du service WebClient'
    Stop-OfficeApps
    Set-Service -Name 'WebClient' -StartupType Automatic -ErrorAction SilentlyContinue
    Restart-Service -Name 'WebClient' -Force -ErrorAction Stop
    Write-Log ('WebClient : {0}, démarrage automatique.' -f (Get-Service WebClient).Status) 'OK'
}

function Set-WebDavSizeLimit {
    if (-not (Assert-Admin 'Limite de taille WebDAV')) { return }
    $msg = "Porter la taille maximale d'un fichier WebDAV à 4 Go (FileSizeLimitInBytes = 4294967295) ?`n`nPar défaut, Windows bloque les fichiers de plus de 50 Mo environ. Le service WebClient sera redémarré."
    if (-not (Confirm-Action 'Limite de taille WebDAV' $msg)) { return }
    Write-Section 'Limite de taille WebDAV'
    $old = (Get-ItemProperty -LiteralPath $Script:WebClientParams -ErrorAction SilentlyContinue).FileSizeLimitInBytes
    Write-Log "Valeur actuelle : $old"
    New-ItemProperty -LiteralPath $Script:WebClientParams -Name 'FileSizeLimitInBytes' -PropertyType DWord -Value ([int]-1) -Force | Out-Null
    Restart-Service -Name 'WebClient' -Force -ErrorAction SilentlyContinue
    Write-Log 'FileSizeLimitInBytes = 4294967295 (4 Go). WebClient redémarré.' 'OK'
    Write-Log "Pour revenir en arrière : même valeur à $old." 
}

function Find-OfficeLockFiles {
    $root = (Read-Text 'Dossier à analyser').Trim()
    if (-not $root -or -not (Test-Path -LiteralPath $root)) { Write-Log "Dossier introuvable : $root" 'ERREUR'; return }
    Write-Section "Fichiers verrous Office dans $root"
    $locks = @(Get-ChildItem -LiteralPath $root -Filter '~$*' -File -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.Extension -match '^\.(xls|xlsx|xlsm|xlsb|doc|docx|docm|ppt|pptx)$' })
    if ($locks.Count -eq 0) { Write-Log 'Aucun fichier verrou trouvé.' 'OK'; return }
    foreach ($l in $locks) { Write-Log ('{0}  (créé le {1:dd/MM/yyyy HH:mm})' -f $l.FullName, $l.LastWriteTime) }
    $msg = "{0} fichier(s) verrou ~$ trouvé(s).`n`nLes supprimer ? Ne le faites que si PERSONNE n'a ces documents ouverts : un verrou récent peut appartenir à un collègue en train de travailler." -f $locks.Count
    if (-not $Script:AllowDelete) { Write-Log ('{0} fichier(s) verrou trouvé(s). Utilisez « Supprimer les fichiers verrous » pour les retirer.' -f $locks.Count) 'ATTENTION'; return }
    foreach ($l in $locks) {
        try { Remove-Item -LiteralPath $l.FullName -Force -ErrorAction Stop; Write-Log "Supprimé : $($l.FullName)" 'OK' }
        catch { Write-Log "Non supprimé (en cours d'utilisation) : $($l.FullName)" 'ATTENTION' }
    }
}


function Read-Text {
    # Les valeurs sont fournies par l'application, dans l'ordre des questions.
    param([string]$Prompt, [string]$Title = $Script:AppName, [string]$Default = '')
    if ($Script:InputQueue -and $Script:InputQueue.Count -gt 0) {
        $v = [string]$Script:InputQueue[0]
        $Script:InputQueue = @($Script:InputQueue | Select-Object -Skip 1)
        return $v
    }
    return $Default
}

# ---------------------------------------------------------------------------
# WEBDAV : approuver le serveur (macros, mode protégé)
# ---------------------------------------------------------------------------
function Set-WebDavTrust {
    if (-not (Assert-Target)) { return }
    $server = (Read-Text "Adresse du serveur WebDAV de l'entreprise, sans https:// (par exemple : monentreprise.netexplorer.pro)" 'Serveur Voltn').Trim().ToLower()
    if (-not $server) { return }
    $server = $server -replace '^https?://', '' -replace '/.*$', ''
    if ($server -notmatch '^[a-z0-9.-]+\.[a-z]{2,}$') { Show-Info "Adresse invalide : $server"; return }
    $letter = (Read-Text 'Lettre du lecteur Voltn (par exemple V), ou laisser vide' 'Lecteur Voltn').Trim().TrimEnd(':').ToUpper()
    if ($letter -and $letter -notmatch '^[A-Z]$') { Show-Info "Lettre invalide : $letter"; return }
    $paths = @("\\$server@SSL\DavWWWRoot\")
    if ($letter) { $paths = @("${letter}:\") + $paths }
    $msg = "Approuver le serveur $server pour $($Script:Target.Name) ?`n`n" +
           "- Ajout de https://$server à la zone Intranet local (fin du mode protégé « fichier provenant d'Internet »)`n" +
           "- Emplacements approuvés Excel, Word et PowerPoint (macros autorisées) :`n  " + ($paths -join "`n  ") + "`n`n" +
           "Ne le faites que pour le serveur de votre entreprise : tout fichier qui s'y trouve pourra exécuter des macros. Une GPO peut remplacer ces réglages."
    if (-not (Confirm-Action 'Approuver le serveur WebDAV' $msg)) { return }
    Write-Section "Approbation de $server pour $($Script:Target.Name)"
    $backup = New-BackupFolder 'ApprobationWebDAV'
    $hive = $null
    try {
        $hive = Mount-TargetHive
        $labels = $server.Split('.')
        $zoneBase = 'Software\Microsoft\Windows\CurrentVersion\Internet Settings\ZoneMap\Domains'
        if ($labels.Count -gt 2) {
            $domain = ($labels[-2..-1]) -join '.'
            $sub = ($labels[0..($labels.Count - 3)]) -join '.'
            $zoneKey = '{0}\{1}\{2}' -f $zoneBase, $domain, $sub
        } else {
            $zoneKey = '{0}\{1}' -f $zoneBase, $server
        }
        $null = & reg.exe export ('{0}\{1}' -f $hive.Reg, $zoneBase) (Join-Path $backup 'ZoneMap.reg') /y 2>&1
        $k = '{0}\{1}' -f $hive.Ps, $zoneKey
        New-Item -Path $k -Force | Out-Null
        New-ItemProperty -LiteralPath $k -Name 'https' -PropertyType DWord -Value 1 -Force | Out-Null
        Write-Log "Zone Intranet : https://$server" 'OK'
        foreach ($app in 'Excel', 'Word', 'PowerPoint') {
            $tl = 'Software\Microsoft\Office\16.0\{0}\Security\Trusted Locations' -f $app
            $tlPs = '{0}\{1}' -f $hive.Ps, $tl
            if (Test-Path -LiteralPath $tlPs) { $null = & reg.exe export ('{0}\{1}' -f $hive.Reg, $tl) (Join-Path $backup ("TrustedLocations_{0}.reg" -f $app)) /y 2>&1 }
            New-Item -Path $tlPs -Force | Out-Null
            New-ItemProperty -LiteralPath $tlPs -Name 'AllowNetworkLocations' -PropertyType DWord -Value 1 -Force | Out-Null
            $i = 0
            foreach ($path in $paths) {
                $i++
                $loc = '{0}\OfficeToolkitWebDAV{1}' -f $tlPs, $i
                New-Item -Path $loc -Force | Out-Null
                New-ItemProperty -LiteralPath $loc -Name 'Path' -PropertyType String -Value $path -Force | Out-Null
                New-ItemProperty -LiteralPath $loc -Name 'AllowSubfolders' -PropertyType DWord -Value 1 -Force | Out-Null
                New-ItemProperty -LiteralPath $loc -Name 'Description' -PropertyType String -Value "WebDAV $server (Office Toolkit)" -Force | Out-Null
            }
            Write-Log "Emplacements approuvés $app : $($paths -join ' ; ')" 'OK'
        }
    } finally { Dismount-TargetHive $hive }
    Write-Log "Sauvegarde : $backup. Effet au prochain lancement d'Office. Un fichier déjà marqué « provenant d'Internet » : clic droit > Propriétés > Débloquer." 'OK'
}

# ---------------------------------------------------------------------------
# OUTLOOK : recherche Windows
# ---------------------------------------------------------------------------
function Show-SearchStatus {
    Write-Section 'Recherche Outlook (Windows Search)'
    $svc = Get-Service -Name 'WSearch' -ErrorAction SilentlyContinue
    if ($svc) {
        $mode = (Get-CimInstance Win32_Service -Filter "Name='WSearch'" -ErrorAction SilentlyContinue).StartMode
        Write-Log ('Service Windows Search : {0} (démarrage : {1})' -f $svc.Status, $mode)
        if ($svc.Status -ne 'Running') { Write-Log 'Service arrêté : la recherche Outlook ne fonctionne pas.' 'ATTENTION' }
    } else { Write-Log 'Service Windows Search absent.' 'ERREUR' }
    $pol = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\Windows Search' -ErrorAction SilentlyContinue
    if ($pol -and $pol.PreventIndexingOutlook -eq 1) { Write-Log 'Une stratégie empêche l''indexation d''Outlook (PreventIndexingOutlook = 1).' 'ATTENTION' }
    $dir = Join-Path $env:ProgramData 'Microsoft\Search\Data\Applications\Windows'
    foreach ($f in 'Windows.edb', 'Windows.db') {
        $file = Join-Path $dir $f
        if (Test-Path -LiteralPath $file) { Write-Log ('Index : {0} ({1} Mo)' -f $file, [math]::Round((Get-Item -LiteralPath $file).Length / 1MB)) }
    }
    Write-Log 'Dans Outlook : Rechercher > Outils de recherche > État de l''indexation, pour voir les éléments restant à indexer.'
}

function Reset-SearchIndex {
    if (-not (Assert-Admin 'Reconstruire l''index de recherche')) { return }
    $msg = "Reconstruire l'index de recherche Windows ?`n`nL'index est effacé puis recréé : la recherche Outlook et Windows sera incomplète pendant plusieurs heures. À faire de préférence en fin de journée, PC allumé."
    if (-not (Confirm-Action 'Index de recherche' $msg)) { return }
    Write-Section 'Reconstruction de l''index de recherche'
    Stop-Service -Name 'WSearch' -Force -ErrorAction Stop
    New-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows Search' -Name 'SetupCompletedSuccessfully' -PropertyType DWord -Value 0 -Force | Out-Null
    Set-Service -Name 'WSearch' -StartupType Automatic
    Start-Service -Name 'WSearch' -ErrorAction Stop
    Write-Log 'Index réinitialisé : la reconstruction démarre en arrière-plan.' 'OK'
}

# ---------------------------------------------------------------------------
# COMPTES ET SÉCURITÉ (Exchange Online)
# ---------------------------------------------------------------------------
function Connect-Exo {
    if (-not (Get-Command Connect-ExchangeOnline -ErrorAction SilentlyContinue)) {
        if (-not (Confirm-Action 'Module Exchange Online' "Le module ExchangeOnlineManagement n'est pas installé.`n`nL'installer maintenant pour votre compte (depuis PowerShell Gallery) ?")) { return $false }
        Install-Module ExchangeOnlineManagement -Scope CurrentUser -Force -AllowClobber -ErrorAction Stop
        Import-Module ExchangeOnlineManagement -ErrorAction Stop
        Write-Log 'Module ExchangeOnlineManagement installé.' 'OK'
    }
    $connected = $false
    try { $connected = [bool](Get-ConnectionInformation -ErrorAction Stop | Where-Object { $_.State -eq 'Connected' }) } catch { }
    if (-not $connected) {
        $upn = Read-Text 'Compte administrateur Microsoft 365 (adresse e-mail)' 'Connexion Exchange Online'
        if (-not $upn) { return $false }
        Write-Log "Connexion à Exchange Online avec $upn..."
        Connect-ExchangeOnline -UserPrincipalName $upn -ShowBanner:$false -ErrorAction Stop
        Write-Log 'Connecté à Exchange Online.' 'OK'
    }
    return $true
}

function Test-CompromisedAccount {
    if (-not (Connect-Exo)) { return }
    $mbx = (Read-Text 'Adresse de la boîte à analyser' 'Compte compromis ?').Trim()
    if (-not $mbx) { return }
    Write-Section "Analyse de sécurité : $mbx"
    $m = Get-Mailbox -Identity $mbx -ErrorAction Stop
    if ($m.ForwardingSmtpAddress -or $m.ForwardingAddress) {
        Write-Log ('TRANSFERT ACTIF : {0} {1} (copie gardée : {2})' -f $m.ForwardingSmtpAddress, $m.ForwardingAddress, $m.DeliverToMailboxAndForward) 'ATTENTION'
    } else { Write-Log 'Aucun transfert au niveau de la boîte.' 'OK' }
    $rules = @(Get-InboxRule -Mailbox $mbx -ErrorAction SilentlyContinue)
    if ($rules.Count -eq 0) { Write-Log 'Aucune règle de boîte de réception.' 'OK' }
    foreach ($r in $rules) {
        $flags = @()
        if ($r.ForwardTo -or $r.ForwardAsAttachmentTo -or $r.RedirectTo) { $flags += 'transfert' }
        if ($r.DeleteMessage) { $flags += 'suppression' }
        if ($r.MarkAsRead) { $flags += 'marque comme lu' }
        if ($r.MoveToFolder -match 'RSS|Historique de la conversation|Conversation History|Archive|Notes|Junk|Courrier indésirable') { $flags += "déplacement vers $($r.MoveToFolder)" }
        if ($r.Name -match '^[\W_.]{1,3}$') { $flags += 'nom suspect' }
        $level = 'INFO'
        if ($flags.Count -gt 0) { $level = 'ATTENTION' }
        Write-Log ('Règle « {0} » (active : {1}) {2}' -f $r.Name, $r.Enabled, ($(if ($flags) { '=> ' + ($flags -join ', ') } else { '' }))) $level
    }
    if (Get-Command Get-MessageTraceV2 -ErrorAction SilentlyContinue) {
        $sent = @(Get-MessageTraceV2 -SenderAddress $m.PrimarySmtpAddress -StartDate (Get-Date).AddDays(-2) -EndDate (Get-Date) -ResultSize 5000 -ErrorAction SilentlyContinue)
        Write-Log ("Messages envoyés sur 48 h : {0}" -f $sent.Count)
        $top = $sent | Group-Object RecipientAddress | Sort-Object Count -Descending | Select-Object -First 5
        foreach ($t in $top) { Write-Log ('  {0} message(s) vers {1}' -f $t.Count, $t.Name) }
        if ($sent.Count -gt 300) { Write-Log 'Volume d''envoi anormal : possible envoi de spam ou d''hameçonnage.' 'ATTENTION' }
    }
    Write-Log 'Si compromis : réinitialiser le mot de passe, révoquer les sessions et exiger un nouvel enregistrement MFA (centre d''administration Entra), puis supprimer les règles et transferts suspects.' 'ATTENTION'
}

function Find-ExternalForwarding {
    if (-not (Connect-Exo)) { return }
    Write-Section 'Transferts vers l''extérieur, toutes boîtes (peut prendre plusieurs minutes)'
    $n = 0
    foreach ($m in Get-Mailbox -ResultSize Unlimited) {
        if ($m.ForwardingSmtpAddress) { Write-Log ('{0} -> {1}' -f $m.PrimarySmtpAddress, $m.ForwardingSmtpAddress) 'ATTENTION'; $n++ }
        foreach ($r in @(Get-InboxRule -Mailbox $m.PrimarySmtpAddress -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -and ($_.ForwardTo -or $_.ForwardAsAttachmentTo -or $_.RedirectTo) })) {
            Write-Log ('{0} : règle « {1} » -> {2}{3}{4}' -f $m.PrimarySmtpAddress, $r.Name, $r.ForwardTo, $r.ForwardAsAttachmentTo, $r.RedirectTo) 'ATTENTION'; $n++
        }
    }
    Write-Log "$n transfert(s) trouvé(s). Vérifier chacun avec l'utilisateur concerné." 'OK'
}

function Invoke-UserDeparture {
    if (-not (Connect-Exo)) { return }
    $user = (Read-Text 'Adresse de l''utilisateur qui quitte l''entreprise' 'Départ d''un utilisateur').Trim()
    if (-not $user) { return }
    $mgr = (Read-Text 'Adresse de la personne qui reprend la boîte (accès sans ajout automatique), ou laisser vide' 'Départ d''un utilisateur').Trim()
    $reply = Read-Text 'Message de réponse automatique, ou laisser vide' 'Départ d''un utilisateur' "Je ne fais plus partie de l'entreprise. Pour toute demande, merci d'écrire à $mgr."
    $m = Get-Mailbox -Identity $user -ErrorAction Stop
    $msg = "Départ de $($m.DisplayName) ($($m.PrimarySmtpAddress)) :`n`n" +
           "1. Conversion en boîte partagée (garde le courrier sans licence, jusqu'à 50 Go)`n" +
           $(if ($mgr) { "2. Accès total pour $mgr, sans ajout automatique dans Outlook`n" } else { '' }) +
           $(if ($reply) { "3. Réponse automatique activée`n" } else { '' }) +
           "4. Retrait de ses droits sur les autres boîtes`n`n" +
           "À faire ensuite dans le centre d'administration : bloquer la connexion, révoquer les sessions, retirer la licence, retirer des groupes."
    if (-not (Confirm-Action 'Départ d''un utilisateur' $msg)) { return }
    Write-Section "Départ de $($m.PrimarySmtpAddress)"
    Set-Mailbox -Identity $user -Type Shared -ErrorAction Stop
    Write-Log 'Boîte convertie en boîte partagée.' 'OK'
    if ($mgr) {
        Add-MailboxPermission -Identity $user -User $mgr -AccessRights FullAccess -AutoMapping $false -ErrorAction Stop | Out-Null
        Write-Log "Accès total donné à $mgr (sans ajout automatique)." 'OK'
    }
    if ($reply) {
        Set-MailboxAutoReplyConfiguration -Identity $user -AutoReplyState Enabled -InternalMessage $reply -ExternalMessage $reply -ExternalAudience All -ErrorAction Stop
        Write-Log 'Réponse automatique activée.' 'OK'
    }
    Write-Log 'Recherche de ses droits sur les autres boîtes (peut prendre quelques minutes)...'
    foreach ($perm in @(Get-Mailbox -ResultSize Unlimited | Get-MailboxPermission -User $user -ErrorAction SilentlyContinue)) {
        Remove-MailboxPermission -Identity $perm.Identity -User $user -AccessRights FullAccess -Confirm:$false -ErrorAction SilentlyContinue
        Write-Log "Droit retiré sur $($perm.Identity)." 'OK'
    }
    Write-Log 'Reste à faire dans le centre d''administration Microsoft 365 / Entra : bloquer la connexion, révoquer les sessions, retirer la licence, retirer des groupes, effacer les appareils mobiles.' 'ATTENTION'
}


# ---------------------------------------------------------------------------
# Fonctions propres à l'application (données structurées)
# ---------------------------------------------------------------------------
function Write-Json {
    param($Object)
    Write-Host ('OTK|JSON|' + (ConvertTo-Json -InputObject $Object -Compress -Depth 6))
}

function Get-ProfilesJson {
    $list = @(Get-UserProfiles | ForEach-Object {
        [pscustomobject]@{ Name = $_.Name; Sid = $_.SID; Path = $_.Path; Loaded = [bool]$_.Loaded }
    })
    $interactive = Get-InteractiveUserSid
    Write-Json ([pscustomobject]@{ Kind = 'profiles'; Computer = $env:COMPUTERNAME; Interactive = $interactive; Profiles = $list })
}

function Get-SummaryJson {
    $os = Get-CimInstance Win32_OperatingSystem -ErrorAction SilentlyContinue
    $disk = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='C:'" -ErrorAction SilentlyContinue
    $c2r = Get-C2RConfig
    $entries = @(Get-OfficeUninstallEntries | ForEach-Object { [pscustomobject]@{ Name = $_.DisplayName; Version = $_.DisplayVersion } })
    $majors = @($entries | ForEach-Object { if ($_.Version) { ($_.Version -split '\.')[0] } } | Sort-Object -Unique)
    $outlook = [pscustomobject]@{ Profiles = @(); Default = $null; Office15Key = $false }
    $files = @()
    if ($Script:Target) {
        $hive = $null
        try {
            $hive = Mount-TargetHive
            $ol = '{0}\Software\Microsoft\Office\16.0\Outlook' -f $hive.Ps
            if (Test-Path -LiteralPath $ol) {
                $outlook.Default = (Get-ItemProperty -LiteralPath $ol -ErrorAction SilentlyContinue).DefaultProfile
                $outlook.Profiles = @(Get-ChildItem -LiteralPath (Join-Path $ol 'Profiles') -ErrorAction SilentlyContinue | ForEach-Object { $_.PSChildName })
            }
            $outlook.Office15Key = Test-Path -LiteralPath ('{0}\Software\Microsoft\Office\15.0' -f $hive.Ps)
        } catch { Write-Log $_.Exception.Message 'ATTENTION' } finally { Dismount-TargetHive $hive }
        $tp = Get-TargetPaths
        foreach ($dir in @($tp.LocalOutlook, $tp.OutlookFilesDoc, $tp.OutlookFilesEn)) {
            if (Test-Path -LiteralPath $dir) {
                $files += @(Get-ChildItem -LiteralPath $dir -Include '*.ost','*.pst' -File -Recurse -ErrorAction SilentlyContinue |
                    ForEach-Object { [pscustomobject]@{ Path = $_.FullName; SizeGb = [math]::Round($_.Length / 1GB, 2) } })
            }
        }
    }
    $wc = Get-Service -Name 'WebClient' -ErrorAction SilentlyContinue
    $lim = $null
    if ($wc) {
        $raw = (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Services\WebClient\Parameters' -ErrorAction SilentlyContinue).FileSizeLimitInBytes
        if ($null -eq $raw) { $raw = 50000000 }
        $lim = [uint32]([int64]$raw -band 0xFFFFFFFFL)
    }
    $voltn = @(Get-ItemProperty -Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*','HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match 'NetExplorer|Voltn' }).Count -gt 0
    $running = @(Get-Process -Name ($Script:OfficeProcesses + $Script:TeamsProcesses) -ErrorAction SilentlyContinue | ForEach-Object { $_.ProcessName } | Sort-Object -Unique)
    Write-Json ([pscustomobject]@{
        Kind = 'summary'
        Computer = $env:COMPUTERNAME
        Os = $(if ($os) { $os.Caption } else { '' })
        Build = $(if ($os) { $os.BuildNumber } else { '' })
        IsAdmin = (Test-IsAdmin)
        FreeGb = $(if ($disk) { [math]::Round($disk.FreeSpace / 1GB, 1) } else { $null })
        OfficeProduct = $(if ($c2r) { $c2r.ProductReleaseIds } else { '' })
        OfficeVersion = $(if ($c2r) { $c2r.VersionToReport } else { '' })
        OfficePlatform = $(if ($c2r) { $c2r.Platform } else { '' })
        OfficeCulture = $(if ($c2r) { $c2r.ClientCulture } else { '' })
        OfficeEntries = $entries
        OfficeMajorVersions = $majors
        Outlook = $outlook
        DataFiles = $files
        WebClientStatus = $(if ($wc) { [string]$wc.Status } else { 'Absent' })
        WebDavLimitBytes = $lim
        VoltnClient = $voltn
        Running = $running
        User = $(if ($Script:Target) { $Script:Target.Name } else { '' })
    })
}

function Get-ComputersJson {
    Write-Log 'Lecture des postes dans l''Active Directory...'
    $searcher = [adsisearcher]'(&(objectCategory=computer)(!(userAccountControl:1.2.840.113556.1.4.803:=2)))'
    $searcher.PageSize = 500
    [void]$searcher.PropertiesToLoad.AddRange(@('name', 'operatingsystem'))
    $found = @()
    try { $found = @($searcher.FindAll()) } catch { Write-Log "Annuaire inaccessible : $($_.Exception.Message)" 'ERREUR'; Write-Json ([pscustomobject]@{ Kind = 'computers'; Computers = @() }); return }
    $names = @($found | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Properties['name'][0]; Os = [string]$_.Properties['operatingsystem'][0] } } |
        Where-Object { $_.Os -notmatch 'Server' } | Sort-Object Name)
    Write-Log ("{0} poste(s) trouvé(s), test de la connexion..." -f $names.Count)
    $pool = [runspacefactory]::CreateRunspacePool(1, 16)
    $pool.Open()
    $probe = {
        param($n, $os)
        $online = $false; $winrm = $false; $user = ''
        try { $online = (New-Object System.Net.NetworkInformation.Ping).Send($n, 600).Status -eq 'Success' } catch { }
        if ($online) {
            try { $null = Test-WSMan -ComputerName $n -ErrorAction Stop; $winrm = $true } catch { }
            if ($winrm) {
                try { $user = [string](Get-CimInstance -ClassName Win32_ComputerSystem -ComputerName $n -OperationTimeoutSec 5 -ErrorAction Stop).UserName } catch { }
            }
        }
        [pscustomobject]@{ Name = $n; Os = $os; Online = $online; WinRm = $winrm; User = $user }
    }
    $jobs = foreach ($c in $names) {
        $ps = [powershell]::Create().AddScript($probe).AddArgument($c.Name).AddArgument($c.Os)
        $ps.RunspacePool = $pool
        [pscustomobject]@{ Ps = $ps; Handle = $ps.BeginInvoke() }
    }
    $result = @(foreach ($j in $jobs) { $j.Ps.EndInvoke($j.Handle); $j.Ps.Dispose() })
    $pool.Close()
    Write-Log ("{0} en ligne, {1} joignable(s) par WinRM." -f @($result | Where-Object Online).Count, @($result | Where-Object WinRm).Count) 'OK'
    Write-Json ([pscustomobject]@{ Kind = 'computers'; Computers = $result })
}

function Install-OfficeOdt {
    param([string]$SetupPath, [string]$ConfigPath)
    if (-not (Assert-Admin 'Installation Office')) { return }
    if (-not (Test-Path -LiteralPath $SetupPath)) { Write-Log "setup.exe introuvable : $SetupPath" 'ERREUR'; return }
    if (-not (Test-Path -LiteralPath $ConfigPath)) { Write-Log "Configuration introuvable : $ConfigPath" 'ERREUR'; return }
    Write-Section 'Installation Office (Office Deployment Tool)'
    Write-Log "Lancement : `"$SetupPath`" /configure `"$ConfigPath`" (peut durer 15 à 60 minutes)"
    $p = Start-Process -FilePath $SetupPath -ArgumentList ('/configure "{0}"' -f $ConfigPath) -PassThru -WindowStyle Hidden -WorkingDirectory (Split-Path -Parent $SetupPath)
    $p.WaitForExit()
    if ($p.ExitCode -eq 0) { Write-Log 'Installation terminée.' 'OK' }
    else { Write-Log ("setup.exe a terminé avec le code {0}. Journaux : %TEMP% et C:\Windows\Temp (fichiers <PC>-*.log)." -f $p.ExitCode) 'ERREUR' }
}

$Script:AllowedActions = @(
    'Invoke-Diagnostic','Stop-OfficeApps','Reset-OutlookConfig','Start-OutlookWithSwitch','Open-MailControlPanel','Start-ScanPst',
    'Show-OutlookAddins','Show-OutlookDataFiles','Show-SearchStatus','Reset-SearchIndex',
    'Clear-M365Identity','Reset-M365Licensing','Show-LicenseStatus','Show-WorkAccounts',
    'Show-OfficeInstalls','Start-OfficeRepair','Start-OfficeUpdate',
    'Clear-TeamsCache','Reset-TeamsApp','Reset-OneDrive',
    'Show-WebDavDiagnostic','Clear-OfficeTempCache','Set-OfficeCachePolicy','Restart-WebClientService','Set-WebDavSizeLimit','Find-OfficeLockFiles','Set-WebDavTrust',
    'Test-CompromisedAccount','Find-ExternalForwarding','Invoke-UserDeparture',
    'Restore-LastBackup','Get-ProfilesJson','Get-SummaryJson','Get-ComputersJson','Install-OfficeOdt',
    'Test-OutlookStart','Start-OutlookPlain','Find-AutoMappedMailboxes','Disable-MailboxAutoMapping'
)

function Invoke-EngineAction {
    param([string]$Action, [string]$Sid, [string[]]$Inputs, [hashtable]$Arguments, [bool]$AllowDelete)
    try {
        if ($Script:AllowedActions -notcontains $Action) { throw "Action inconnue : $Action" }
        $Script:InputQueue = @($Inputs | Where-Object { $null -ne $_ })
        $Script:AllowDelete = $AllowDelete
        $Script:Target = $null
        if ($Sid) {
            $Script:Target = Get-UserProfiles | Where-Object { $_.SID -eq $Sid } | Select-Object -First 1
            if (-not $Script:Target) { Write-Log "Profil utilisateur $Sid introuvable sur $env:COMPUTERNAME." 'ERREUR'; return }
        }
        if (-not $Arguments) { $Arguments = @{} }
        & $Action @Arguments
    } catch {
        Write-Log $_.Exception.Message 'ERREUR'
    }
}

# ---------------------------------------------------------------------------
# Assistant « Outlook ne démarre pas »
# ---------------------------------------------------------------------------
function Test-OutlookStart {
    # Lance Outlook (dans la session qui exécute l'outil) et regarde si sa fenêtre principale s'ouvre.
    # La fenêtre principale s'appelle « Boîte de réception - adresse - Outlook » ; la boîte d'erreur s'appelle « Microsoft Outlook ».
    param([string]$Switch = '', [int]$Seconds = 45, [bool]$Twice = $false, [bool]$LeaveOpen = $true)
    $exe = Get-OutlookExe
    if (-not $exe) { Write-Log 'OUTLOOK.EXE introuvable.' 'ERREUR'; Write-Json ([pscustomobject]@{ Kind = 'olstart'; Ok = $false; Runs = @() }); return }
    Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $runs = @()
    $count = 1
    if ($Twice) { $count = 2 }
    for ($i = 1; $i -le $count; $i++) {
        $label = 'Lancement'
        if ($Switch) { $label = "Lancement avec $Switch" }
        if ($Twice) { $label = "$label ($i/$count)" }
        Write-Log "$label…"
        if ($Switch -and $i -eq 1) { Start-Process -FilePath $exe -ArgumentList $Switch } else { Start-Process -FilePath $exe }
        $start = Get-Date
        $ok = $false; $title = ''; $exited = $false
        while (((Get-Date) - $start).TotalSeconds -lt $Seconds) {
            Start-Sleep -Seconds 2
            $procs = @(Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue)
            if ($procs.Count -eq 0) {
                if (((Get-Date) - $start).TotalSeconds -gt 10) { $exited = $true; break }
                continue
            }
            $title = (@($procs | ForEach-Object { $_.MainWindowTitle } | Where-Object { $_ }) -join ' | ')
            if ($title -match ' - .*Outlook') { $ok = $true; break }
        }
        if ($ok) { Write-Log "Outlook ouvert : « $title »." 'OK' }
        elseif ($exited) { Write-Log 'Outlook s''est fermé sans ouvrir sa fenêtre.' 'ATTENTION' }
        else { Write-Log ("Outlook ne s'est pas ouvert en {0} s (fenêtre : « {1} »)." -f $Seconds, $title) 'ATTENTION' }
        $runs += [pscustomobject]@{ Ok = $ok; Title = $title }
        $last = ($i -eq $count)
        if (-not $ok -or -not $last -or -not $LeaveOpen) {
            foreach ($p in @(Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue)) {
                if ($ok) { [void]$p.CloseMainWindow() }
            }
            $wait = 0
            while ($ok -and $wait -lt 20 -and (Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue)) { Start-Sleep -Seconds 1; $wait++ }
            Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 3
        }
        if (-not $ok) { break }
    }
    $all = (@($runs | Where-Object { -not $_.Ok }).Count -eq 0) -and $runs.Count -eq $count
    Write-Json ([pscustomobject]@{ Kind = 'olstart'; Ok = $all; Runs = $runs; Switch = $Switch })
}

function Start-OutlookPlain {
    $exe = Get-OutlookExe
    if (-not $exe) { Write-Log 'OUTLOOK.EXE introuvable.' 'ERREUR'; return }
    Get-Process -Name OUTLOOK -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Process -FilePath $exe
    Write-Log 'Outlook lancé.'
}

function Find-AutoMappedMailboxes {
    if (-not (Connect-Exo)) { return }
    $user = (Read-Text 'Adresse de l''utilisateur').Trim()
    if (-not $user) { return }
    Write-Section "Boîtes sur lesquelles $user a un accès total (peut prendre quelques minutes)"
    $perms = @(Get-Mailbox -ResultSize Unlimited | Get-MailboxPermission -User $user -ErrorAction SilentlyContinue |
        Where-Object { $_.AccessRights -contains 'FullAccess' -and -not $_.IsInherited })
    $names = @($perms | ForEach-Object { [string]$_.Identity } | Sort-Object -Unique)
    if ($names.Count -eq 0) { Write-Log 'Aucune autre boîte : rien n''est ajouté automatiquement par des droits actuels.' 'OK' }
    foreach ($n in $names) { Write-Log "Accès total sur : $n (ajoutée automatiquement dans Outlook si le droit a été donné avec le mappage automatique, le réglage par défaut)" 'ATTENTION' }
    Write-Json ([pscustomobject]@{ Kind = 'automap'; User = $user; Mailboxes = $names })
}

function Disable-MailboxAutoMapping {
    # Redonne le droit avec -AutoMapping $false : l'accès est conservé, la boîte ne s'ajoute plus seule.
    if (-not (Connect-Exo)) { return }
    $user = (Read-Text 'Adresse de l''utilisateur').Trim()
    $list = @((Read-Text 'Boîtes, séparées par des points-virgules') -split ';' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if (-not $user -or $list.Count -eq 0) { return }
    Write-Section "Arrêt de l'ajout automatique pour $user"
    foreach ($m in $list) {
        try {
            Add-MailboxPermission -Identity $m -User $user -AccessRights FullAccess -AutoMapping $false -ErrorAction Stop | Out-Null
            Write-Log "$m : accès conservé, ajout automatique arrêté." 'OK'
        } catch { Write-Log "$m : $($_.Exception.Message)" 'ERREUR' }
    }
    Write-Log 'Le changement côté serveur peut prendre de 30 minutes à quelques heures.' 'ATTENTION'
}

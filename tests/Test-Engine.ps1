# Essai réel du moteur sous Windows PowerShell 5.1 : en local puis par WinRM sur la même machine.
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot '..\src\ParcToolkit\Scripts\Runner.ps1'
$me = $env:COMPUTERNAME
$script:failed = 0
function Run([string]$Action, $A = @{}, [bool]$Remote = $false, [string[]]$On = @($me), [string]$PsExec = '', [string[]]$Files = @()) {
    $f = [System.IO.Path]::GetTempFileName()
    [System.IO.File]::WriteAllText($f, (ConvertTo-Json @{ Action = $Action; Computers = $On; Args = $A; Throttle = 4; ForceRemote = $Remote; PsExec = $PsExec; ForcePsExec = [bool]$PsExec; Files = $Files; Minutes = 10 } -Depth 5))
    @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -RequestFile $f)
}
function Check([string]$Name, $Lines, [scriptblock]$Test) {
    $ok = $false; try { $ok = [bool](& $Test) } catch { Write-Host $_ }
    if ($ok) { Write-Host "OK    $Name" } else { $script:failed++; Write-Host "ECHEC $Name"; $Lines | Select-Object -First 12 | ForEach-Object { Write-Host "      $(([string]$_).Substring(0, [math]::Min(400, ([string]$_).Length)))" } }
}
function Json($Lines) { ConvertFrom-Json (($Lines | Where-Object { $_ -match '^PTK\|[^|]*\|JSON\|' } | Select-Object -First 1) -split '\|', 4)[3] }

# Activation : le script envoyé par PsExec, exécuté tel quel dans un processus séparé
. ([scriptblock]::Create([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\ParcToolkit\Scripts\Parc.Local.ps1'))))
$allow = @('127.0.0.1', '192.0.2.50')
$enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes((Get-WinRmScript 'Enable' $allow)))
$o = @(powershell.exe -NoProfile -NonInteractive -EncodedCommand $enc)
Check 'activation WinRM' $o { $LASTEXITCODE -eq 0 -and ($o -match 'Running') }
$fw = @(Get-NetFirewallRule -Name 'WINRM-HTTP-In-TCP*' | Get-NetFirewallAddressFilter)
Check 'pare-feu limité aux adresses d''administration' $fw { $fw.Count -gt 0 -and -not ($fw | Where-Object { Compare-Object @($_.RemoteAddress) $allow }) }

# AnyDesk factice : seuls l'identifiant et l'alias doivent sortir
New-Item -ItemType Directory -Force "$env:ProgramData\AnyDesk" | Out-Null
Set-Content "$env:ProgramData\AnyDesk\system.conf" "ad.anynet.pwd_hash=SECRET-A-NE-PAS-LIRE`nad.anynet.id=123456789`nad.anynet.alias=poste-essai@ad"
foreach ($remote in $false, $true) {
    $w = if ($remote) { 'WinRM' } else { 'local' }
    $l = Run 'Get-Inventory' @{} $remote
    Check "$w inventaire" $l { $j = Json $l; $j.Os -match 'Windows' -and $j.Disks.Count -ge 1 -and $j.Networks[0].Mac -match ':' -and $j.Software.Count -gt 3 -and $l[-1] -match 'DONE\|OK' }
    Check "$w inventaire : mémoire libre et fichiers temporaires" $l { $j = Json $l; $j.RamFreeGB -gt 0 -and $j.RamFreeGB -lt $j.RamGB -and ($null -eq $j.TempMB -or $j.TempMB -ge 0) }
    Check "$w Bureau à distance et AnyDesk" $l { $j = Json $l; $j.RemoteDesktop.Port -eq 3389 -and $j.AnyDesk.Id -eq '123456789' -and $j.AnyDesk.Alias -eq 'poste-essai@ad' -and -not ($l -match 'SECRET') }
    $l = Run 'Set-RemoteDesktop' @{ Enable = $true; Addresses = @('192.0.2.50') } $remote
    Check "$w serveur : Bureau à distance non modifié" $l { $l[-1] -match 'DONE\|ERREUR' }
    $l = Run 'Set-RemoteDesktop' @{ Enable = $true; Addresses = @(); AllowServer = $true } $remote
    Check "$w Bureau à distance refusé sans adresse" $l { $l[-1] -match 'DONE\|ERREUR' }
    $l = Run 'Set-RemoteDesktop' @{ Enable = $true; Addresses = @('192.0.2.50'); AllowServer = $true } $remote
    Check "$w Bureau à distance activé" $l { (Json $l).RemoteDesktop.Enabled -and (Json $l).RemoteDesktop.Nla -and (Get-NetFirewallRule -Name ParcToolkit-RDP | Get-NetFirewallAddressFilter).RemoteAddress -eq '192.0.2.50' }
    $l = Run 'Set-RemoteDesktop' @{ Enable = $false; AllowServer = $true } $remote
    Check "$w Bureau à distance désactivé" $l { -not (Json $l).RemoteDesktop.Enabled -and -not (Get-NetFirewallRule -Name ParcToolkit-RDP -ErrorAction SilentlyContinue) }
    $l = Run 'Get-Health' @{} $remote; Check "$w relevé du matin" $l { $j = Json $l; $j.Disks.Count -ge 1 -and $j.LastBoot -and $l[-1] -match 'DONE\|OK' -and (($l -join '').Length -lt 4000) }
    $l = Run 'Get-ServiceList' @{} $remote; Check "$w services" $l { (Json $l).Items.Count -gt 50 }
    $l = Run 'Get-ProcessList' @{} $remote; Check "$w processus" $l { (Json $l).Items.Count -gt 10 }
    $l = Run 'Show-RecentErrors' @{} $remote; Check "$w erreurs 24 h" $l { $l[-1] -match 'DONE\|(OK|ATTENTION)' }
    $l = Run 'Clear-DnsCache' @{} $remote; Check "$w cache DNS" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Clear-PrintQueue' @{} $remote; Check "$w spouleur" $l { $l[-1] -match 'DONE\|OK' -and (Get-Service Spooler).Status -eq 'Running' }
    $l = Run 'Set-ServiceState' @{ Name = 'Spooler'; Verb = 'Restart' } $remote; Check "$w redémarrer un service" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Update-GroupPolicy' @{} $remote; Check "$w GPO" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Restart-Poste' @{ Minutes = 60; Text = 'Essai "accentué" & sûr' } $remote; Check "$w redémarrage programmé" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Stop-PosteRestart' @{} $remote; Check "$w redémarrage annulé" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Clear-TempFiles; whoami' @{} $remote; Check "$w action inconnue refusée" $l { $l[-1] -match 'DONE\|ERREUR' }

    # Fichiers temporaires : ancien supprimé, récent gardé, lien non suivi
    $t = Join-Path $env:SystemRoot 'Temp\ptk-essai'; $out = Join-Path $env:SystemDrive '\ptk-hors-temp'
    New-Item -ItemType Directory -Force $t, $out | Out-Null
    foreach ($p in "$t\vieux.tmp", "$out\precieux.txt") { Set-Content $p 'x'; $i = Get-Item $p; $i.CreationTime = $i.LastWriteTime = (Get-Date).AddDays(-30) }
    Set-Content "$t\recent.tmp" 'x'
    cmd /c mklink /J "$t\lien" $out | Out-Null
    $l = Run 'Clear-TempFiles' @{ Days = 7; Simulate = $true } $remote; Check "$w simulation" $l { (Test-Path "$t\vieux.tmp") -and $l[-1] -match 'DONE\|OK' }
    $l = Run 'Clear-TempFiles' @{ Days = 7; Simulate = $false } $remote
    Check "$w nettoyage" $l { -not (Test-Path "$t\vieux.tmp") -and (Test-Path "$t\recent.tmp") -and (Test-Path "$out\precieux.txt") }
    cmd /c rmdir "$t\lien"; Remove-Item $t, $out -Recurse -Force
}

# ---- 0.5 : logiciels, scripts, Office, mises à jour, par les trois chemins
$cmd = Join-Path $env:TEMP 'faux-installateur.exe'; Copy-Item "$env:SystemRoot\System32\cmd.exe" $cmd -Force
$hash = $hash1 = (Get-FileHash $cmd).Hash
$px2 = ''
try { $px2 = Join-Path $env:TEMP 'PsExec64.exe'; Invoke-WebRequest 'https://live.sysinternals.com/PsExec64.exe' -OutFile $px2 -UseBasicParsing } catch { $px2 = '' }
$ways = @(@('local', $false, ''), @('WinRM', $true, '')); if ($px2) { $ways += , @('PsExec', $true, $px2) }
foreach ($x in $ways) {
    $w, $remote, $exe = $x
    $l = Run 'Install-Package' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'faux-installateur.exe'; Arguments = '/c exit 0'; Sha256 = $hash } $remote @($me) $exe @($cmd)
    Check "$w installation" $l { $l[-1] -match 'DONE\|OK' }
    $l = Run 'Install-Package' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'faux-installateur.exe'; Arguments = '/c exit 3010'; Sha256 = $hash } $remote @($me) $exe @($cmd)
    Check "$w installation : redémarrage signalé" $l { ($l -match 'redémarrage est nécessaire') -and $l[-1] -match 'DONE\|ATTENTION' }
    $l = Run 'Install-Package' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'faux-installateur.exe'; Arguments = ''; Sha256 = 'AB' } $remote @($me) $exe @($cmd)
    Check "$w fichier altéré refusé" $l { $l[-1] -match 'DONE\|ERREUR' -and ($l -match 'ne correspond pas') }
    $k = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PTK-Essai'
    New-Item $k -Force | Out-Null
    Set-ItemProperty $k DisplayName 'Logiciel Essai é'; Set-ItemProperty $k DisplayVersion '1.0'; Set-ItemProperty $k UninstallString '"C:\Windows\System32\cmd.exe" /c'
    $l = Run 'Uninstall-Software' @{ Name = 'Logiciel Essai é'; Version = '1.0'; Arguments = '' } $remote @($me) $exe
    Check "$w désinstallation sans option silencieuse : refus clair" $l { ($l -match 'options') -and (Test-Path $k) }
    Set-ItemProperty $k QuietUninstallString '"C:\Windows\System32\reg.exe" delete HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PTK-Essai /f'
    $l = Run 'Uninstall-Software' @{ Name = 'Logiciel Essai é'; Version = ''; Arguments = '' } $remote @($me) $exe
    Check "$w désinstallation" $l { $l[-1] -match 'DONE\|OK' -and -not (Test-Path $k) }
    $l = Run 'Invoke-CustomScript' @{ Code = "Write-Output 'été | barre'`nWrite-Warning 'attention'`n[pscustomobject]@{ A = 1; B = 'deux' }`nGet-Item C:\nexistepas" } $remote @($me) $exe
    Check "$w script personnel" $l { ($l -match 'INFO\|été \| barre') -and ($l -match 'ATTENTION\|attention') -and ($l -match 'A = 1 ; B = deux') -and $l[-1] -match 'DONE\|ERREUR' }
    $l = Run 'Invoke-CustomScript' @{ Code = 'if (' } $remote @($me) $exe
    Check "$w script mal écrit signalé" $l { $l[-1] -match 'DONE\|ERREUR' }
    $l = Run 'Show-OfficeInstalls' @{ Sid = ''; Args = @{} } $remote @($me) $exe
    Check "$w Office : installations" $l { ($l -match 'Office') -and $l[-1] -match 'DONE\|(OK|ATTENTION)' }
    $l = Run 'Get-ProfilesJson' @{ Sid = ''; Args = @{} } $remote @($me) $exe
    Check "$w Office : utilisateurs" $l { (Json $l).Profiles.Count -ge 1 }
    $l = Run 'Remove-OfficeComplete' @{ Sid = ''; Args = @{ Simulation = $true } } $remote @($me) $exe
    Check "$w Office : simulation de désinstallation" $l { ($l -match 'Simulation terminée') -and $l[-1] -notmatch 'DONE\|ERREUR' }
}
# Outlook : sauvegarde puis restauration sur le profil qui lance l'essai
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$ol = 'HKCU:\Software\Microsoft\Office\16.0\Outlook'
New-Item $ol -Force | Out-Null; Set-ItemProperty $ol DefaultProfile 'ProfilEssai'
$l = Run 'Reset-OutlookConfig' @{ Sid = $sid; Args = @{} } $true
Check 'Office : configuration Outlook réinitialisée' $l { -not (Test-Path $ol) -and $l[-1] -match 'DONE\|OK' }
$l = Run 'Restore-LastBackup' @{ Sid = $sid; Args = @{} } $true
Check 'Office : configuration Outlook restaurée' $l { (Get-ItemProperty $ol).DefaultProfile -eq 'ProfilEssai' }
Check 'sauvegardes réservées aux administrateurs' (Get-Acl "$env:ProgramFiles\ParcToolkit\Office").Access { @((Get-Acl "$env:ProgramFiles\ParcToolkit\Office").Access | Where-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -notin 'S-1-5-18', 'S-1-5-32-544' }).Count -eq 0 }
. ([scriptblock]::Create([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\ParcToolkit\Scripts\Parc.Core.ps1'))))
function Test-Moi([string]$X) { "OK|$X é $([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)" }
$l = @(Invoke-AsSystem @('Test-Moi') "Test-Moi 'abc'" 3)
Check 'tâche système jetable' $l { $l[0] -eq 'OK|abc é S-1-5-18' -and -not (Get-ScheduledTask -TaskName 'ParcToolkit-*' -ErrorAction SilentlyContinue) }
$l = Run 'Get-WindowsUpdates' @{} $true
Check 'recherche des mises à jour : réponse ou erreur claire' $l { ($l -match '\|JSON\|') -or ($l -match '\|ERREUR\|') }
$l | Select-Object -Last 3 | ForEach-Object { Write-Host "      info : $(([string]$_).Substring(0, [math]::Min(200, ([string]$_).Length)))" }
$todo = @($(try { (Json $l).Items } catch { }))
if ($todo.Count) {
    $l = Run 'Install-WindowsUpdates' @{ Ids = @($todo[0].Id) } $true
    Check 'installation réelle d''une mise à jour, par WinRM' $l { ($l -match 'Installée : ') -and $l[-1] -notmatch 'DONE\|ERREUR' }
    $l | Select-Object -Last 3 | ForEach-Object { Write-Host "      info : $(([string]$_).Substring(0, [math]::Min(200, ([string]$_).Length)))" }
} else { Write-Host 'IGNORÉ installation de mise à jour : rien à installer' }
# Serveurs : tâches Robocopy réelles, directe et par script ; le mot de passe du script ne doit pas sortir
$src = Join-Path $env:TEMP 'ptk-src'; $dst = Join-Path $env:TEMP 'ptk-dst'; New-Item -ItemType Directory -Force $src | Out-Null; Set-Content "$src\a.txt" 'x'
$bat = Join-Path $env:TEMP 'ptk copie.bat'
Set-Content $bat "@echo off`r`nrem robocopy ancienne`r`nset MDP=SECRET-SCRIPT`r`nset SRC=$src`r`nnet use Z: \\serveur\x /user:admin SECRET-SCRIPT`r`nrobocopy %SRC% `"$dst`" /MIR"
[void](Register-ScheduledTask -TaskName 'PTK directe' -User 'SYSTEM' -Action (New-ScheduledTaskAction -Execute 'robocopy.exe' -Argument "`"$src`" `"$dst`" /E") -Force)
[void](Register-ScheduledTask -TaskName 'PTK script' -User 'SYSTEM' -Action (New-ScheduledTaskAction -Execute 'cmd.exe' -Argument "/c `"$bat`"") -Force)
[void](Register-ScheduledTask -TaskName 'PTK echec' -User 'SYSTEM' -Action (New-ScheduledTaskAction -Execute 'robocopy.exe' -Argument "C:\ptk-absent `"$dst`" /R:0") -Force)
'PTK directe', 'PTK echec' | ForEach-Object { Start-ScheduledTask $_ }
for ($i = 0; $i -lt 30 -and (Get-ScheduledTask 'PTK*' | Where-Object State -eq 'Running'); $i++) { Start-Sleep 1 }
foreach ($way in $ways) {
    $w, $remote, $exe = $way
    $l = Run 'Get-ServerStatus' @{} $remote @($me) $exe
    Check "$w état du serveur" $l { $j = Json $l; $j.Disks.Count -ge 1 -and $j.Os -match 'Server' -and $j.LastBoot -and $l[-1] -match 'DONE\|OK' }
    Check "$w copies planifiées : directe, script, échec" $l { $c = (Json $l).Copies; $a = $c | Where-Object Name -eq 'PTK directe'; $b = $c | Where-Object Name -eq 'PTK script'; $e = $c | Where-Object Name -eq 'PTK echec'
        $a.Result -eq 1 -and -not $a.Mirror -and $a.LastRun -and $b.Mirror -and $b.Lines.Count -eq 1 -and $b.Lines[0] -match 'ptk-src' -and -not $b.LastRun -and $e.Result -eq 16 }
    Check "$w copies : aucun mot de passe" $l { -not ($l -match 'SECRET-SCRIPT') }
}
$j = Json $l; Write-Host "      info : rôles $($j.Roles -join ', ') ; services arrêtés : $($j.StoppedServices -join ', ') ; sauvegarde $($j.WindowsBackup) $($j.BackupTools -join ', ')"
Unregister-ScheduledTask -TaskName 'PTK*' -Confirm:$false -ErrorAction SilentlyContinue; Get-ScheduledTask 'PTK*' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false
# Hyper-V réel, s'il est actif ici : une VM jamais démarrée, avec un point de contrôle
if (Get-Command New-VM -ErrorAction SilentlyContinue) {
    try {
        $vhd = Join-Path $env:TEMP 'ptk-essai.vhdx'
        [void](New-VM -Name 'PTK-ESSAI' -MemoryStartupBytes 512MB -NewVHDPath $vhd -NewVHDSizeBytes 1GB -ErrorAction Stop)
        Checkpoint-VM -Name 'PTK-ESSAI' -SnapshotName 'avant' -ErrorAction Stop
        foreach ($way in $ways) {
            $l = Run 'Get-ServerStatus' @{} $way[1] @($me) $way[2]
            Check "$($way[0]) VM Hyper-V réelle et son point de contrôle" $l { $v = (Json $l).Vms | Where-Object Name -eq 'PTK-ESSAI'; $v.State -eq 'Off' -and $v.Checkpoints -eq 1 -and $v.OldestCheckpoint -and -not (Json $l).VmError }
        }
        Remove-VM -Name 'PTK-ESSAI' -Force
    } catch { Write-Host "IGNORÉ Hyper-V réel : $($_.Exception.Message)" }
}
# Hyper-V : valeurs simulées (VM en marche, plusieurs points de contrôle)
$vmTest = & {
    . ([scriptblock]::Create([System.IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\src\ParcToolkit\Scripts\Parc.Core.ps1'))))
    function Get-VM { [pscustomobject]@{ Name = 'VM-A'; State = 'Running'; MemoryAssigned = 8GB; Uptime = [timespan]::FromDays(20.5) }; [pscustomobject]@{ Name = 'VM-B'; State = 'Off'; MemoryAssigned = 0; Uptime = [timespan]::Zero } }
    function Get-VMSnapshot { param($VMName) if ($VMName -eq 'VM-A') { [pscustomobject]@{ CreationTime = [datetime]'2026-01-05 10:00' }; [pscustomobject]@{ CreationTime = [datetime]'2025-12-01 10:00' } } }
    function Get-VMHardDiskDrive { param($VMName) [pscustomobject]@{ Path = 'x' } }
    function Get-VHD { param($Path) [pscustomobject]@{ FileSize = 50GB } }
    @(Get-VmList)
}
Check 'machines virtuelles (Hyper-V simulé)' @($vmTest) { $vmTest.Count -eq 2 -and $vmTest[0].Checkpoints -eq 2 -and $vmTest[0].OldestCheckpoint -like '2025-12-01*' -and $vmTest[0].DiskGB -eq 50 -and $vmTest[0].UptimeDays -eq 20 -and $vmTest[1].State -eq 'Off' }
Check 'rien ne reste dans Windows' @(Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') { -not (Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') }

$l = Run 'Test-Poste' @{} $false @($me, 'poste-inexistant.invalid')
Check 'test : poste prêt et poste inconnu' $l { ($l -match "^PTK\|$me\|JSON.*Prêt") -and ($l -match 'inexistant.*Inconnu du DNS') }
$l = Run 'Get-Inventory' @{} $false @('poste-inexistant.invalid')
Check 'poste injoignable signalé' $l { $l[-1] -match 'DONE\|ERREUR' }
$l = Run 'Enable-WinRm' @{ PsExec = 'x'; Addresses = @("1.2.3.4'; calc") } $false @('pc1')
Check 'adresse invalide refusée' $l { $l -match 'invalide' }
$l = Run 'Enable-WinRm' @{ PsExec = 'x'; Addresses = @() } $false @('192.0.2.1')
Check 'poste éteint : message clair' $l { $l -match 'éteint ou injoignable' }

# PsExec réel sur cette machine
try {
    $px = Join-Path $env:TEMP 'PsExec64.exe'
    Invoke-WebRequest 'https://live.sysinternals.com/PsExec64.exe' -OutFile $px -UseBasicParsing
    if ((Get-AuthenticodeSignature $px).SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'signature' }
    # Le texte de sortie de PsExec se perd parfois : comme l'application, l'essai se fie au code de retour.
    $r = Invoke-PsExec $me $px "if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18') { exit 7 } else { exit 8 }"
    $l = Run 'Get-Inventory' @{} $true @($me) $px
    Check 'secours PsExec : inventaire' $l { $j = Json $l; $j.Os -match 'Windows' -and $j.Software.Count -gt 3 -and $j.AnyDesk.Id -eq '123456789' -and ($l -match '\|VIA\|psexec') -and $l[-1] -match 'DONE\|OK' }
    $l = Run 'Clear-TempFiles' @{ Days = 7; Simulate = $true } $true @($me) $px
    Check 'secours PsExec : accents conservés' $l { ($l -match 'récupérables') -and $l[-1] -match 'DONE\|OK' }
    Check 'secours PsExec : rien ne reste sur le poste' @(Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') { -not (Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') }
    Check 'PsExec en SYSTEM' @($r.Err, $r.Code) { $r.Code -eq 7 }
} catch { Write-Host "IGNORÉ PsExec : $($_.Exception.Message)" }

# AnyDesk réel : installation silencieuse, mot de passe réglé puis changé par PsExec
$ad = Join-Path $env:TEMP 'AnyDesk.exe'; $ready = $false
try { Invoke-WebRequest 'https://download.anydesk.com/AnyDesk.exe' -OutFile $ad -UseBasicParsing; $ready = (Get-AuthenticodeSignature $ad).Status -eq 'Valid' } catch { Write-Host "AnyDesk : $($_.Exception.Message)" }
if ($ready) {
    Remove-Item "$env:ProgramData\AnyDesk" -Recurse -Force
    Add-Type -AssemblyName System.Security
    function Protect-Text([string]$t) { [Convert]::ToBase64String([System.Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($t), [Text.Encoding]::ASCII.GetBytes('ParcToolkit'), 'CurrentUser')) }
    # Valeurs seules, jamais affichées : on vérifie qu'un mot de passe est enregistré et qu'il change.
    function Get-Marks { @(Get-ChildItem "$env:ProgramData\AnyDesk" -Filter *.conf -Recurse | Get-Content | Where-Object { $_ -match '^[\w.]*(pwd|salt)[\w.]*=.+' }) }
    $one = 'Essai-' + [guid]::NewGuid().ToString('N').Substring(0, 12); $two = 'Essai-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
    $l = Run 'Install-AnyDesk' @{ Folder = ''; File = ''; Sha256 = ''; Secret = (Protect-Text $one) }
    Check 'AnyDesk absent sans installateur : refus clair' $l { $l[-1] -match 'DONE\|ERREUR' }
    $l = Run 'Install-AnyDesk' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'AnyDesk.exe'; Sha256 = (Get-FileHash $ad).Hash; Secret = (Protect-Text $one) } $true @($me) '' @($ad)
    $l | ForEach-Object { Write-Host "      info : $(([string]$_).Substring(0, [math]::Min(200, ([string]$_).Length)))" }
    $m1 = Get-Marks
    Write-Host "      info : réglages présents : $(($m1 | ForEach-Object { ($_ -split '=')[0] }) -join ', ')"
    Check 'AnyDesk réel installé par WinRM, mot de passe réglé' $l { (Get-Service 'AnyDesk*').Status -eq 'Running' -and ($l -match 'Mot de passe d.accès réglé') -and $m1.Count -gt 0 -and $l[-1] -notmatch 'DONE\|ERREUR' }
    Check 'AnyDesk : mot de passe absent des résultats et des réglages' $l { -not ($l -match $one) -and -not ($m1 -match $one) }
    $hash = { param($t) -join ([System.Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($t)) | ForEach-Object { $_.ToString('x2') }) }
    function Test-Password([string]$pw) {
        $v = @(Get-Marks | ForEach-Object { ($_ -split '=', 2)[1].Trim() })
        foreach ($s in $v) { if ($v -contains (& $hash ($pw + $s))) { return $true } }
        return $false
    }
    Write-Host "      info : empreinte reconnue, exact $(Test-Password $one), avec espace $(Test-Password "$one "), avec retour $(Test-Password "$one`r")"
    if ($px2) {
        $l = Run 'Install-AnyDesk' @{ Folder = ''; File = ''; Sha256 = ''; Secret = (Protect-Text $two) } $true @($me) $px2
        $l | ForEach-Object { Write-Host "      info : $(([string]$_).Substring(0, [math]::Min(200, ([string]$_).Length)))" }
        Check 'AnyDesk : mot de passe changé par PsExec' $l { ($l -match 'Mot de passe d.accès réglé') -and [string](Get-Marks) -ne [string]$m1 }
        Write-Host "      info : empreinte après PsExec, exact $(Test-Password $two)"
    }
    Check 'AnyDesk : rien ne reste dans Windows' @() { -not (Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') }
    function Remove-AnyDesk {
        Start-Process "${env:ProgramFiles(x86)}\AnyDesk\AnyDesk.exe" '--silent --remove' -Wait
        for ($i = 0; $i -lt 30 -and (Get-Service 'AnyDesk*'); $i++) { Start-Sleep -Seconds 2 }
        Get-Process AnyDesk -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        Remove-Item "$env:ProgramData\AnyDesk" -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($px2) {
        # Poste sans AnyDesk et sans WinRM : tout passe par PsExec, installation comprise
        Remove-AnyDesk
        Check 'AnyDesk retiré avant l''essai PsExec' @(Get-Service 'AnyDesk*') { -not (Get-Service 'AnyDesk*') -and -not (Test-Path "$env:ProgramData\AnyDesk\system.conf") }
        Get-Service WinRM | Stop-Service -Force
        $l = Run 'Install-AnyDesk' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'AnyDesk.exe'; Sha256 = (Get-FileHash $ad).Hash; Secret = (Protect-Text $two) } $true @($me) $px2 @($ad)
        Write-Host "      info : WinRM $((Get-Service WinRM).Status)"
        $l | ForEach-Object { Write-Host "      info : $(([string]$_).Substring(0, [math]::Min(200, ([string]$_).Length)))" }
        Check 'AnyDesk réel installé par PsExec, WinRM arrêté, mot de passe réglé' $l { (Get-Service WinRM).Status -eq 'Stopped' -and ($l -match '\|VIA\|psexec') -and ($l -match 'AnyDesk est installé') -and (Get-Service 'AnyDesk*').Status -eq 'Running' -and ($l -match 'Mot de passe d.accès réglé') -and @(Get-Marks).Count -gt 0 -and (Json $l).AnyDesk.Id -and $l[-1] -match 'DONE\|OK' }
        Check 'AnyDesk par PsExec : rien ne reste dans Windows' @() { -not (Get-ChildItem $env:SystemRoot -Filter 'ParcToolkit-*') }
        Start-Service WinRM
    }
    Remove-AnyDesk
} else { Write-Host 'IGNORÉ AnyDesk réel : téléchargement impossible' }

$l = Run 'Clear-DnsCache' @{} $false @($me, 'ptk-absent-1', 'ptk-absent-2')
Check 'chaque poste annonce son début, une fois et avant le reste' $l { $ok = $true; foreach ($c in $me, 'ptk-absent-1', 'ptk-absent-2') { $x = @($l | Where-Object { $_ -like "PTK|$c|*" }); $ok = $ok -and $x[0] -eq "PTK|$c|START|" -and @($x -like '*|START|').Count -eq 1 -and $x[-1] -like '*|DONE|*' }; $ok }

# 0.8 : réveil, veille, fichier qui accompagne un installateur
foreach ($remote in $false, $true) {
    $w = if ($remote) { 'WinRM' } else { 'local' }
    $udp = New-Object System.Net.Sockets.UdpClient 9; $udp.Client.ReceiveTimeout = 3000
    try {
        $l = Run 'Send-Wake' @{ Macs = @('02:00:5E:00:00:21', 'pas-une-mac') } $remote
        $from = New-Object System.Net.IPEndPoint ([System.Net.IPAddress]::Any), 0
        $b = $udp.Receive([ref]$from)
        Check "$w signal de réveil reçu sur le réseau, au bon format" $l { $l[-1] -match 'DONE\|OK' -and $b.Length -eq 102 -and -not ($b[0..5] -ne 255) -and ([BitConverter]::ToString($b, 6) -eq (@('02-00-5E-00-00-21') * 16 -join '-')) }
    } catch { Check "$w signal de réveil reçu sur le réseau" $l { Write-Host $_; $false } } finally { $udp.Close() }
    $l = Run 'Send-Wake' @{ Macs = @('00:00:00:00:00:00') } $remote; Check "$w adresse MAC vide refusée" $l { $l[-1] -match 'DONE\|ERREUR' }
    $pw = 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power'; Set-ItemProperty $pw HiberbootEnabled 1 -Type DWord
    $l = Run 'Enable-WakeOnLan' @{} $remote; Check "$w réveil autorisé : démarrage rapide coupé" $l { (Get-ItemProperty $pw).HiberbootEnabled -eq 0 -and $l[-1] -notmatch 'DONE\|ERREUR' }
    powercfg.exe /change standby-timeout-ac 30
    $l = Run 'Disable-Sleep' @{} $remote; Check "$w pas de veille sur secteur" $l { ((powercfg.exe /query SCHEME_CURRENT SUB_SLEEP STANDBYIDLE | Select-String '0x[0-9a-f]{8}' | Select-Object -Last 2)[0] -match '0x00000000') -and $l[-1] -match 'DONE\|OK' }
    $cfg = Join-Path $env:TEMP 'config essai.txt'; Set-Content $cfg 'contenu-essai'; $res = Join-Path $env:SystemDrive '\ptk-res.txt'; Remove-Item $res -ErrorAction SilentlyContinue
    $l = Run 'Install-Package' @{ Folder = '%SystemRoot%\@@DOSSIER@@'; File = 'faux-installateur.exe'; Arguments = "/c copy `"{dossier}\config essai.txt`" $res"; Sha256 = $hash1 } $remote @($me) '' @($cmd, $cfg)
    Check "$w installateur : {dossier} désigne les fichiers copiés" $l { (Get-Content $res) -eq 'contenu-essai' -and $l[-1] -match 'DONE\|OK' }
    Remove-Item $res -ErrorAction SilentlyContinue
}

if ($script:failed) { Write-Host "$script:failed échec(s)"; exit 1 }
exit 0

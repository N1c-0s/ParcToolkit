# Parc.Core.ps1 - actions exécutées sur le poste visé (Windows PowerShell 5.1), localement ou par WinRM.
# Rien n'est installé ni laissé sur le poste. Chaque fonction écrit des lignes « NIVEAU|texte ».

function ConvertTo-Line($Object) { 'JSON|' + (ConvertTo-Json -InputObject $Object -Depth 5 -Compress) }
function Get-Try([scriptblock]$Block, $Default = '') { try { $v = & $Block; if ($null -eq $v) { $Default } else { $v } } catch { $Default } }
function Get-DateText($Date, [string]$Format = 'yyyy-MM-dd HH:mm') { if ($Date) { ([datetime]$Date).ToString($Format) } else { '' } }

function Get-OpenUser {
    $u = [string](Get-CimInstance Win32_ComputerSystem).UserName
    if ($u) { return $u }
    # Session Bureau à distance : propriétaire de l'explorateur
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'")) {
        $o = Invoke-CimMethod -InputObject $p -MethodName GetOwner
        if ($o.User) { return "$($o.Domain)\$($o.User)" }
    }
    return ''
}

function Get-Software {
    $paths = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*')
    $paths += @(Get-ChildItem Registry::HKEY_USERS -ErrorAction SilentlyContinue | Where-Object { $_.PSChildName -match '^S-1-(5-21|12-1)-[\d-]+$' } |
        ForEach-Object { "Registry::HKEY_USERS\$($_.PSChildName)\Software\Microsoft\Windows\CurrentVersion\Uninstall\*" })
    Get-ItemProperty -Path $paths -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -and $_.SystemComponent -ne 1 -and -not $_.ParentKeyName } |
        ForEach-Object { [pscustomobject]@{ Name = ([string]$_.DisplayName).Trim(); Version = [string]$_.DisplayVersion; Publisher = [string]$_.Publisher } } |
        Sort-Object Name, Version -Unique
}

function Get-RemoteDesktop {
    $base = 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server'
    $deny = (Get-ItemProperty $base).fDenyTSConnections
    $policy = (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\Terminal Services' -ErrorAction SilentlyContinue).fDenyTSConnections
    $tcp = Get-ItemProperty "$base\WinStations\RDP-Tcp"
    $edition = [string](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').EditionID
    [pscustomobject]@{
        Enabled = [bool]($(if ($null -ne $policy) { $policy } else { $deny }) -eq 0); ByPolicy = [bool]($null -ne $policy)
        Nla = [bool]($tcp.UserAuthentication -eq 1); Port = [int]$tcp.PortNumber; Supported = [bool]($edition -notlike 'Core*')
    }
}

function Set-RemoteDesktop($A) {
    $rule = 'ParcToolkit-RDP'
    if ((Get-CimInstance Win32_OperatingSystem).ProductType -ne 1 -and -not $A.AllowServer) { 'ERREUR|Serveur : son Bureau à distance n''est pas modifié depuis ici.'; return }
    $now = Get-RemoteDesktop
    if ($now.ByPolicy) { 'ERREUR|Réglage imposé par une GPO : modifiez-le dans la GPO « Services Bureau à distance ».'; return }
    $base = 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server'
    if ($A.Enable) {
        if (-not $now.Supported) { 'ERREUR|Windows Famille ne peut pas recevoir de Bureau à distance.'; return }
        $addr = @($A.Addresses | Where-Object { $_ })
        if (-not $addr.Count) { 'ERREUR|Indiquez d''abord les adresses d''administration dans Réglages.'; return }
        if (@($addr | Where-Object { $_ -notmatch '^\d{1,3}(\.\d{1,3}){3}(/\d{1,2})?$' }).Count) { 'ERREUR|Adresse d''administration invalide.'; return }
        # Pare-feu et authentification d'abord : l'accès ne s'ouvre qu'une fois protégé.
        Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        $null = New-NetFirewallRule -Name $rule -DisplayName 'Bureau à distance (ParcToolkit)' -Direction Inbound -Action Allow -Protocol TCP -LocalPort $now.Port -RemoteAddress $addr -ErrorAction Stop
        Set-ItemProperty "$base\WinStations\RDP-Tcp" -Name UserAuthentication -Value 1 -ErrorAction Stop
        Set-ItemProperty $base -Name fDenyTSConnections -Value 0 -ErrorAction Stop
        "OK|Bureau à distance activé, réservé à $($addr -join ', ')."
        $wide = @(Get-NetFirewallRule -Group '@FirewallAPI.dll,-28752' -ErrorAction SilentlyContinue | Where-Object { $_.Enabled -eq 'True' })
        if ($wide.Count) { 'ATTENTION|Les règles Windows d''origine du Bureau à distance sont aussi actives : d''autres PC du réseau peuvent se connecter.' }
    } else {
        Set-ItemProperty $base -Name fDenyTSConnections -Value 1 -ErrorAction Stop
        Get-NetFirewallRule -Name $rule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
        'OK|Bureau à distance désactivé. Une session déjà ouverte n''est pas coupée.'
    }
    ConvertTo-Line ([pscustomobject]@{ Kind = 'rdp'; RemoteDesktop = Get-RemoteDesktop })
}

function Get-AnyDesk {
    # Seuls l'identifiant et l'alias sont lus : jamais le mot de passe ni les autres réglages.
    $svc = Get-CimInstance Win32_Service | Where-Object { $_.Name -like 'AnyDesk*' } | Select-Object -First 1
    $exe = if ($svc -and $svc.PathName -match '^"?(.+?\.exe)') { $Matches[1] } else { '' }
    $confs = @(Get-ChildItem "$env:ProgramData\AnyDesk" -Filter system.conf -Recurse -Depth 1 -ErrorAction SilentlyContinue)
    $portable = $false
    if (-not $confs.Count) {
        $confs = @(Get-CimInstance Win32_UserProfile -Filter 'Special=FALSE' | ForEach-Object { Get-Item "$($_.LocalPath)\AppData\Roaming\AnyDesk\system.conf" -ErrorAction SilentlyContinue })
        $portable = [bool]$confs.Count
    }
    if (-not $svc -and -not $confs.Count) { return $null }
    $id = ''; $alias = ''
    foreach ($f in @($confs | Sort-Object LastWriteTime -Descending)) {
        foreach ($l in @(Get-Content -LiteralPath $f.FullName -ErrorAction SilentlyContinue)) {
            if (-not $id -and $l -match '^ad\.anynet\.id=(\d{6,12})\s*$') { $id = $Matches[1] }
            if (-not $alias -and $l -match '^ad\.anynet\.alias=([\w.@-]{1,80})\s*$') { $alias = $Matches[1] }
        }
        if ($id) { break }
    }
    [pscustomobject]@{ Id = $id; Alias = $alias; Portable = $portable; Running = [bool]($svc.State -eq 'Running')
        Version = [string](Get-Try { if ($exe) { (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Trim() } }) }
}

function Get-AnyDeskService {
    Get-CimInstance Win32_Service | Where-Object { $_.Name -like 'AnyDesk*' -and $_.PathName -match '^"?(.+?\.exe)' } | Select-Object -First 1
}

function Install-AnyDesk($A) {
    $svc = Get-AnyDeskService
    if ($svc) { 'INFO|AnyDesk est déjà installé sur ce poste : il n''est pas réinstallé.' }
    elseif (-not $A.File) { 'ERREUR|AnyDesk n''est pas installé sur ce poste : choisissez un installateur.'; return }
    else {
        $options = if ($A.File -match '\.msi$') { '' } else { "--install `"${env:ProgramFiles(x86)}\AnyDesk`" --start-with-win --silent --create-shortcuts" }
        $out = @(Install-Package ([pscustomobject]@{ Folder = $A.Folder; File = $A.File; Sha256 = $A.Sha256; Arguments = $options }))
        $out | Where-Object { $_ -notlike 'OK|*' }
        # L'installateur peut rendre la main avant que le service existe.
        for ($i = 0; $i -lt 30 -and -not ($svc = Get-AnyDeskService); $i++) { Start-Sleep -Seconds 2 }
        if (-not $svc) { 'ERREUR|AnyDesk ne s''est pas installé. L''antivirus l''a peut-être bloqué : voyez la console ESET.'; return }
        'OK|AnyDesk est installé.'
    }
    if ($svc.State -ne 'Running') { Start-Service -Name $svc.Name -ErrorAction SilentlyContinue }
    $exe = [regex]::Match($svc.PathName, '^"?(.+?\.exe)').Groups[1].Value
    # L'identifiant est attribué par AnyDesk à la première connexion à Internet.
    for ($i = 0; $i -lt 20; $i++) { $info = Get-AnyDesk; if ($info.Id) { break }; Start-Sleep -Seconds 2 }

    if ($A.Password) {
        # Par l'entrée standard : un mot de passe en ligne de commande serait visible dans la liste des processus.
        $psi = New-Object System.Diagnostics.ProcessStartInfo $exe, '--set-password'
        $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardInput = $true
        $p = [System.Diagnostics.Process]::Start($psi)
        $bytes = [System.Text.Encoding]::ASCII.GetBytes([string]$A.Password + "`r`n")
        $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
        $p.StandardInput.BaseStream.Close()
        if (-not $p.WaitForExit(60000)) { try { $p.Kill() } catch { }; 'ERREUR|AnyDesk n''a pas répondu : mot de passe non réglé.' }
        elseif ($p.ExitCode -ne 0) { "ERREUR|AnyDesk a refusé le mot de passe (code $($p.ExitCode))." }
        else { 'OK|Mot de passe d''accès réglé.' }
    }
    if ($info.Id) { "OK|Identifiant AnyDesk : $($info.Id)" } else { 'ATTENTION|Pas encore d''identifiant : le poste doit joindre Internet. Utilisez « Lire l''identifiant » dans une minute.' }
    if ($info) { ConvertTo-Line ([pscustomobject]@{ Kind = 'anydesk'; AnyDesk = $info }) }
}

function Get-Inventory($A) {
    'INFO|Lecture de l''inventaire...'
    $cs = Get-CimInstance Win32_ComputerSystem
    $os = Get-CimInstance Win32_OperatingSystem
    $bios = Get-CimInstance Win32_BIOS
    $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
    $disks = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object { $_.Size -gt 0 } | ForEach-Object {
        [pscustomobject]@{ Letter = [string]$_.DeviceID; SizeGB = [math]::Round($_.Size / 1GB, 1); FreeGB = [math]::Round($_.FreeSpace / 1GB, 1) } })
    $phys = @(Get-Try { Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ Name = [string]$_.FriendlyName; Media = [string]$_.MediaType; Health = [string]$_.HealthStatus } } } @())
    $nets = @(Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=TRUE' | ForEach-Object {
        [pscustomobject]@{
            Name = [string]$_.Description; Mac = [string]$_.MACAddress
            Ip = [string](@($_.IPAddress | Where-Object { $_ -match '^\d+\.' }) -join ', ')
            Gateway = [string](@($_.DefaultIPGateway) -join ', '); Dhcp = [bool]$_.DHCPEnabled
        } })
    $av = @(Get-Try { Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct -ErrorAction Stop | ForEach-Object {
        [pscustomobject]@{ Name = [string]$_.displayName; Active = [bool]($_.productState -band 0x1000); UpToDate = -not [bool]($_.productState -band 0x10) } } } @())
    $bl = [string](Get-Try { if ((Get-BitLockerVolume -MountPoint $env:SystemDrive -ErrorAction Stop).ProtectionStatus -eq 'On') { 'Activé' } else { 'Désactivé' } } 'Non lisible')
    $reboot = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
              (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
    $fix = Get-Try { Get-CimInstance Win32_QuickFixEngineering | ForEach-Object { try { [datetime]$_.InstalledOn } catch { } } | Sort-Object -Descending | Select-Object -First 1 } $null
    $c2r = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Office\ClickToRun\Configuration' -ErrorAction SilentlyContinue
    $build = "$($cv.CurrentBuild).$($cv.UBR)"
    ConvertTo-Line ([pscustomobject]@{
        Kind = 'inventory'; Date = (Get-Date).ToString('yyyy-MM-dd HH:mm')
        Domain = [string]$cs.Domain; Manufacturer = ([string]$cs.Manufacturer).Trim(); Model = ([string]$cs.Model).Trim()
        Serial = ([string]$bios.SerialNumber).Trim(); Bios = [string]$bios.SMBIOSBIOSVersion
        Cpu = ([string](Get-CimInstance Win32_Processor | Select-Object -First 1).Name).Trim()
        RamGB = [math]::Round($cs.TotalPhysicalMemory / 1GB, 1)
        RamFreeGB = [math]::Round($os.FreePhysicalMemory / 1MB, 1); TempMB = Get-Try { Get-TempSize } $null
        Laptop = [bool](Get-CimInstance Win32_Battery)
        Server = [bool]($os.ProductType -ne 1)
        Os = ([string]$os.Caption).Trim(); Release = [string]$cv.DisplayVersion; Build = $build
        Installed = Get-DateText $os.InstallDate 'yyyy-MM-dd'; LastBoot = Get-DateText $os.LastBootUpTime
        LastUpdate = Get-DateText $fix 'yyyy-MM-dd'; RebootPending = [bool]$reboot
        User = [string](Get-Try { Get-OpenUser }); BitLocker = $bl; Antivirus = $av
        RemoteDesktop = Get-Try { Get-RemoteDesktop } $null; AnyDesk = Get-Try { Get-AnyDesk } $null
        Office = [string]$c2r.ProductReleaseIds; OfficeVersion = [string]$c2r.VersionToReport
        Disks = $disks; PhysicalDisks = $phys; Networks = $nets; Software = @(Get-Software)
    })
    'OK|Inventaire lu.'
}

function Get-Health($A) {
    # Version légère de l'inventaire, pour le relevé du matin : pas de logiciels ni de matériel.
    $os = Get-CimInstance Win32_OperatingSystem
    $disks = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object { $_.Size -gt 0 } | ForEach-Object {
        [pscustomobject]@{ Letter = [string]$_.DeviceID; SizeGB = [math]::Round($_.Size / 1GB, 1); FreeGB = [math]::Round($_.FreeSpace / 1GB, 1) } })
    $phys = @(Get-Try { Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ Name = [string]$_.FriendlyName; Media = [string]$_.MediaType; Health = [string]$_.HealthStatus } } } @())
    $av = @(Get-Try { Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct -ErrorAction Stop | ForEach-Object {
        [pscustomobject]@{ Name = [string]$_.displayName; Active = [bool]($_.productState -band 0x1000); UpToDate = -not [bool]($_.productState -band 0x10) } } } @())
    $reboot = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
              (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')
    ConvertTo-Line ([pscustomobject]@{ Kind = 'health'; Date = (Get-Date).ToString('yyyy-MM-dd HH:mm'); LastBoot = Get-DateText $os.LastBootUpTime
        RebootPending = [bool]$reboot; User = [string](Get-Try { Get-OpenUser }); Disks = $disks; PhysicalDisks = $phys; Antivirus = $av })
}

function Get-ServiceList($A) {
    $l = @(Get-CimInstance Win32_Service | Sort-Object DisplayName | ForEach-Object {
        [pscustomobject]@{ Name = [string]$_.Name; Title = [string]$_.DisplayName; State = $(if ($_.State -eq 'Running') { 'Démarré' } else { 'Arrêté' }); Start = [string]$_.StartMode; Account = [string]$_.StartName } })
    ConvertTo-Line ([pscustomobject]@{ Kind = 'services'; Items = $l })
    "OK|$($l.Count) services lus."
}

function Get-ProcessList($A) {
    $l = @(Get-Process | Sort-Object WorkingSet64 -Descending | ForEach-Object {
        [pscustomobject]@{ Id = [int]$_.Id; Name = [string]$_.ProcessName; MemoryMB = [math]::Round($_.WorkingSet64 / 1MB, 1); CpuSec = [math]::Round([double]$_.CPU, 1) } })
    ConvertTo-Line ([pscustomobject]@{ Kind = 'processes'; Items = $l })
    "OK|$($l.Count) processus lus."
}

function Set-ServiceState($A) {
    $s = Get-Service -Name $A.Name -ErrorAction Stop
    switch ($A.Verb) {
        'Start'   { Start-Service -InputObject $s -ErrorAction Stop }
        'Stop'    { Stop-Service -InputObject $s -Force -ErrorAction Stop }
        'Restart' { Restart-Service -InputObject $s -Force -ErrorAction Stop }
        default   { throw "Commande de service inconnue : $($A.Verb)" }
    }
    $s.Refresh()
    "OK|Service $($s.DisplayName) : $($s.Status)."
}

function Stop-OneProcess($A) {
    $p = Get-Process -Id ([int]$A.Id) -ErrorAction Stop
    if ($p.ProcessName -ne $A.Name) { throw "Le processus $($A.Id) n'est plus $($A.Name) : actualisez la liste." }
    Stop-Process -InputObject $p -Force -ErrorAction Stop
    "OK|$($A.Name) ($($A.Id)) arrêté."
}

function Show-RecentErrors($A) {
    $since = (Get-Date).AddHours(-24)
    $ev = @(Get-WinEvent -FilterHashtable @{ LogName = 'System', 'Application'; Level = 1, 2; StartTime = $since } -MaxEvents 1000 -ErrorAction SilentlyContinue)
    if (-not $ev.Count) { 'OK|Aucune erreur dans les journaux Système et Application depuis 24 h.'; return }
    "ATTENTION|$($ev.Count) erreur(s) depuis 24 h. Les plus fréquentes :"
    $ev | Group-Object ProviderName, Id | Sort-Object Count -Descending | Select-Object -First 10 | ForEach-Object {
        $e = $_.Group[0]
        $m = ([string]$e.Message -replace '\s+', ' ')
        if ($m.Length -gt 200) { $m = $m.Substring(0, 200) + '...' }
        "INFO|$($_.Count) x $($e.ProviderName) ($($e.Id)), dernière à $($e.TimeCreated.ToString('HH:mm')) : $m"
    }
}

function New-AdminFolder([string]$Path) {
    # Réservé à SYSTEM et aux administrateurs dès sa création.
    if (Test-Path -LiteralPath $Path) { return }
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm('D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
    [void][System.IO.Directory]::CreateDirectory($Path, $acl)
}

function Remove-OldFiles([string[]]$Roots, [datetime]$Limit, [bool]$Simulate, [datetime]$Until = [datetime]::MaxValue) {
    $link = [System.IO.FileAttributes]::ReparsePoint
    $count = 0; $bytes = [long]0; $kept = 0
    foreach ($root in $Roots) {
        $dir = New-Object System.IO.DirectoryInfo $root
        if (-not $dir.Exists -or ($dir.Attributes -band $link)) { continue }
        $stack = New-Object System.Collections.Stack
        $stack.Push($dir)
        while ($stack.Count) {
            if ($Simulate -and (Get-Date) -gt $Until) { break }
            $d = $stack.Pop()
            try { $entries = @($d.GetFileSystemInfos()) } catch { continue }
            foreach ($e in $entries) {
                # Les liens ne sont jamais suivis : ils pourraient mener hors du dossier.
                if ($e.Attributes -band $link) { continue }
                if ($e -is [System.IO.DirectoryInfo]) { $stack.Push($e); continue }
                if ($e.LastWriteTime -ge $Limit -or $e.CreationTime -ge $Limit) { continue }
                $len = $e.Length
                if (-not $Simulate) { try { $e.Delete() } catch { $kept++; continue } }
                $count++; $bytes += $len
            }
        }
    }
    [pscustomobject]@{ Count = $count; Bytes = $bytes; Kept = $kept }
}

function Get-TempRoots {
    "$env:SystemRoot\Temp"
    Get-CimInstance Win32_UserProfile -Filter 'Special=FALSE' | ForEach-Object { Join-Path $_.LocalPath 'AppData\Local\Temp' }
}

# Taille récupérable, en Mo. Abandonne après 8 secondes plutôt que de ralentir l'inventaire.
function Get-TempSize {
    $limit = (Get-Date).AddDays(-7); $end = (Get-Date).AddSeconds(8); $bytes = [long]0
    foreach ($root in @(Get-TempRoots)) {
        if ((Get-Date) -gt $end) { return $null }
        $bytes += (Remove-OldFiles @($root) $limit $true $end).Bytes
    }
    if ((Get-Date) -gt $end) { return $null }
    [math]::Round($bytes / 1MB)
}

function Clear-TempFiles($A) {
    $days = [math]::Max(1, [int]$A.Days)
    $simulate = [bool]$A.Simulate
    $roots = @(Get-TempRoots)
    $r = Remove-OldFiles $roots (Get-Date).AddDays(-$days) $simulate
    $size = '{0:N1} Mo' -f ($r.Bytes / 1MB)
    if ($simulate) { "OK|$($r.Count) fichier(s) temporaire(s) de plus de $days jours, $size récupérables. Rien n'a été supprimé." }
    else { "OK|$($r.Count) fichier(s) supprimé(s), $size récupérés ($($r.Kept) en cours d'utilisation, conservés)." }
}

# ---------------------------------------------------------------- Logiciels
function Write-InstallResult([int]$Code, [string]$What, [string]$Log) {
    switch ($Code) {
        0 { "OK|$What : terminé." }
        { $_ -in 3010, 1641 } { "OK|$What : terminé."; 'ATTENTION|Un redémarrage est nécessaire.' }
        1602 { "ERREUR|$What : annulé." }
        1618 { "ERREUR|$What : une autre installation est en cours sur le poste. Réessayez plus tard." }
        1638 { "ERREUR|$What : une autre version est déjà installée." }
        { $_ -in 1605, 1614 } { "ATTENTION|$What : déjà désinstallé." }
        default {
            "ERREUR|$What : échec, code $Code."
            if ($Log -and (Test-Path -LiteralPath $Log)) {
                Get-Content -LiteralPath $Log -ErrorAction SilentlyContinue | Where-Object { $_ -match 'erreur \d|error \d|-- Er' } | Select-Object -Last 3 | ForEach-Object { "INFO|$_" }
            }
        }
    }
}

function Start-Hidden([string]$File, [string]$Arguments, [int]$Minutes) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo $File, $Arguments
    $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
    $psi.WorkingDirectory = [System.IO.Path]::GetTempPath()
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit($Minutes * 60000)) { throw "Toujours en cours après $Minutes minutes : l'installateur attend peut-être une réponse à l'écran. Vérifiez les options silencieuses." }
    return $p.ExitCode
}

function Install-Package($A) {
    $dir = [Environment]::ExpandEnvironmentVariables([string]$A.Folder)
    $file = Join-Path $dir $A.File
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $A.Sha256) { 'ERREUR|Le fichier reçu ne correspond pas à l''original : installation annulée.'; return }
    "INFO|Installation de $($A.File)..."
    $log = Join-Path $dir 'installation.log'
    # « {dossier} » : là où les fichiers ont été copiés sur le poste, pour une option comme /configure {dossier}\config.xml
    $A.Arguments = ([string]$A.Arguments).Replace('{dossier}', $dir)
    switch ([System.IO.Path]::GetExtension($file).ToLowerInvariant()) {
        '.msi' { $code = Start-Hidden "$env:SystemRoot\System32\msiexec.exe" "/i `"$file`" /qn /norestart /l*v `"$log`" $($A.Arguments)" 45 }
        '.msp' { $code = Start-Hidden "$env:SystemRoot\System32\msiexec.exe" "/p `"$file`" /qn /norestart /l*v `"$log`" $($A.Arguments)" 45 }
        '.exe' { $code = Start-Hidden $file ([string]$A.Arguments) 45 }
        default { 'ERREUR|Type de fichier non pris en charge.'; return }
    }
    Write-InstallResult $code $A.File $log
}

function Uninstall-Software($A) {
    $keys = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*')
    $found = @(Get-ItemProperty -Path $keys -ErrorAction SilentlyContinue | Where-Object { ([string]$_.DisplayName).Trim() -eq $A.Name -and (-not $A.Version -or [string]$_.DisplayVersion -eq $A.Version) })
    if (-not $found.Count) { "ERREUR|$($A.Name) introuvable pour l'ensemble du poste. S'il est installé pour un seul utilisateur, il se retire depuis sa session."; return }
    foreach ($e in $found) {
        $what = "$($e.DisplayName) $($e.DisplayVersion)"
        "INFO|Désinstallation de $what..."
        if ($e.WindowsInstaller -eq 1 -and $e.PSChildName -match '^\{[0-9A-Fa-f-]{36}\}$') {
            Write-InstallResult (Start-Hidden "$env:SystemRoot\System32\msiexec.exe" "/x $($e.PSChildName) /qn /norestart" 40) $what ''
            continue
        }
        $line = [string]$e.QuietUninstallString
        if (-not $line) {
            if (-not $A.Arguments) { "ERREUR|$what ne déclare pas de désinstallation silencieuse. Relancez en indiquant ses options (souvent /S ou /VERYSILENT). Commande déclarée : $($e.UninstallString)"; continue }
            $line = "$($e.UninstallString) $($A.Arguments)"
        }
        if ($line -match '^\s*"([^"]+)"\s*(.*)$' -or $line -match '^\s*(.+?\.exe)\s*(.*)$') { $exe = $Matches[1]; $rest = $Matches[2] } else { "ERREUR|Commande de désinstallation illisible : $line"; continue }
        $code = Start-Hidden $exe $rest 40
        # Beaucoup de désinstallateurs rendent la main avant d'avoir fini.
        for ($i = 0; $i -lt 30 -and (Test-Path -LiteralPath $e.PSPath); $i++) { Start-Sleep -Seconds 2 }
        if (Test-Path -LiteralPath $e.PSPath) { "ATTENTION|$what : terminé avec le code $code, mais toujours présent dans la liste des programmes." } else { "OK|$what : désinstallé." }
    }
}

# ---------------------------------------------------------------- Serveurs (lecture seule)
function Get-StoppedServices {
    # Automatiques mais arrêtés. Ceux que Windows démarre sur un déclencheur, et ceux qui s'arrêtent d'eux-mêmes, ne comptent pas.
    $normal = '^(sppsvc|MapsBroker|gupdate|gupdatem|edgeupdate|edgeupdatem|GoogleUpdater.*|RemoteRegistry|TrustedInstaller|clr_optimization.*|ShellHWDetection|WbioSrvc|CDPSvc|dbupdate|tiledatamodelsvc|OneSyncSvc.*|CDPUserSvc.*)$'
    @(Get-CimInstance Win32_Service -Filter "StartMode='Auto' AND State<>'Running'" | Where-Object {
        $_.Name -notmatch $normal -and -not (Test-Path "HKLM:\SYSTEM\CurrentControlSet\Services\$($_.Name)\TriggerInfo") } | ForEach-Object { [string]$_.DisplayName })
}

function Get-VmList {
    if (-not (Get-Command Get-VM -ErrorAction SilentlyContinue)) { return }
    foreach ($vm in @(Get-VM -ErrorAction Stop)) {
        $cp = @(Get-VMSnapshot -VMName $vm.Name -ErrorAction SilentlyContinue | Sort-Object CreationTime)
        $size = 0
        foreach ($d in @(Get-VMHardDiskDrive -VMName $vm.Name -ErrorAction SilentlyContinue)) { $size += [double](Get-Try { (Get-VHD -Path $d.Path -ErrorAction Stop).FileSize } 0) }
        [pscustomobject]@{ Name = [string]$vm.Name; State = [string]$vm.State; MemoryGB = [math]::Round($vm.MemoryAssigned / 1GB, 1); DiskGB = [math]::Round($size / 1GB)
            UptimeDays = [math]::Floor($vm.Uptime.TotalDays); Checkpoints = $cp.Count; OldestCheckpoint = $(if ($cp.Count) { Get-DateText $cp[0].CreationTime } else { '' }) }
    }
}

function Get-CopyTasks {
    # Tâches planifiées qui lancent Robocopy, directement ou par un .bat, .cmd ou .ps1. Seules les lignes Robocopy sortent du poste.
    $secret = '(?i)pass|pwd|mdp|secret|/user'
    foreach ($t in @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object { $_.TaskPath -notlike '\Microsoft\*' })) {
        $lines = @(); $script = ''
        foreach ($a in @($t.Actions | Where-Object { $_.Execute })) {
            $cmd = [Environment]::ExpandEnvironmentVariables("$($a.Execute) $($a.Arguments)")
            if ($cmd -match '(?i)robocopy' -and $cmd -notmatch '(?i)\.(bat|cmd|ps1)') { $lines += $cmd; continue }
            foreach ($m in [regex]::Matches($cmd, '(?i)(?:[a-z]:|\\)\\[^"<>|]*?\.(?:bat|cmd|ps1)')) {
                $vars = @{}
                foreach ($l in @(Get-Content -LiteralPath $m.Value -ErrorAction SilentlyContinue)) {
                    if ($l -match $secret -or $l -match '^\s*(rem\b|::|#)') { continue }
                    if ($l -match '^\s*@?set\s+"?([\w]+)=([^"]*)"?\s*$') { $vars["%$($Matches[1])%"] = $Matches[2].Trim() }
                    elseif ($l -match '^\s*\$(\w+)\s*=\s*["'']([^"'']*)["'']\s*$') { $vars["`$$($Matches[1])"] = $Matches[2] }
                    elseif ($l -match '(?i)robocopy') {
                        foreach ($k in @($vars.Keys | Sort-Object Length -Descending)) { $l = $l -ireplace [regex]::Escape($k), $vars[$k].Replace('$', '$$') }
                        $lines += $l.Trim(); $script = $m.Value
                    }
                }
            }
        }
        $lines = @($lines | Where-Object { $_ -notmatch $secret })
        if (-not $lines.Count) { continue }
        $i = Get-Try { $t | Get-ScheduledTaskInfo } $null
        [pscustomobject]@{ Name = [string]$t.TaskName; Script = [string]$script; Lines = @($lines | Select-Object -First 15 | ForEach-Object { ([string]$_).Substring(0, [math]::Min(300, ([string]$_).Length)) })
            Mirror = [bool]($lines -match '(?i)\s/(MIR|PURGE)\b'); Enabled = ([string]$t.State -ne 'Disabled'); Running = ([string]$t.State -eq 'Running')
            LastRun = $(if ($i -and $i.LastRunTime -and $i.LastRunTime.Year -gt 2000) { Get-DateText $i.LastRunTime } else { '' })
            NextRun = $(if ($i -and $i.NextRunTime) { Get-DateText $i.NextRunTime } else { '' }); Result = [long]$(if ($i) { $i.LastTaskResult } else { -1 }) }
    }
}

function Get-ServerStatus($A) {
    'INFO|Lecture de l''état du serveur...'
    $os = Get-CimInstance Win32_OperatingSystem
    $names = @(Get-CimInstance Win32_Service | ForEach-Object { [string]$_.Name })
    $has = { param($p) [bool]($names -match $p) }
    $shares = @(Get-CimInstance Win32_Share -Filter 'Type=0' | Where-Object { $_.Name -notmatch '\$$|^(SYSVOL|NETLOGON|print)' })
    $roles = @(
        if (& $has '^NTDS$') { 'Contrôleur de domaine' }
        if (& $has '^vmms$') { 'Hyper-V' }
        if (& $has '^DHCPServer$') { 'DHCP' }
        if (& $has '^MSSQL(SERVER$|\$)') { 'SQL' }
        if (& $has '^W3SVC$') { 'Web' }
        if ($shares.Count) { "Fichiers ($($shares.Count) partage(s))" }
    )
    $vmError = ''; $vms = @()
    try { $vms = @(Get-VmList) } catch { $vmError = $_.Exception.Message }
    $tools = @(@{ 'Veeam' = '^Veeam'; 'Acronis' = '^Acronis|^MMS$'; 'Backup Exec' = '^BackupExec'; 'Altaro' = 'Altaro'; 'Nakivo' = 'nakivo'; 'Azure Backup' = '^obengine$'; 'Synology Active Backup' = 'Synology Active Backup'; 'QNAP NetBak' = 'NetBak' }.GetEnumerator() |
        Where-Object { & $has $_.Value } | ForEach-Object { $_.Key } | Sort-Object)
    $wsb = Get-Try { if (Get-Command Get-WBSummary -ErrorAction SilentlyContinue) { $s = Get-WBSummary; if ($s.LastSuccessfulBackupTime.Year -gt 2000) { Get-DateText $s.LastSuccessfulBackupTime } else { 'jamais' } } }
    $status = [pscustomobject]@{ Kind = 'server'; Date = (Get-Date).ToString('yyyy-MM-dd HH:mm'); Os = [string]$os.Caption; LastBoot = Get-DateText $os.LastBootUpTime; Roles = $roles
        RebootPending = ((Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'))
        MemoryGB = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1); MemoryFreeGB = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
        Disks = @(Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Where-Object { $_.Size -gt 0 } | ForEach-Object { [pscustomobject]@{ Letter = [string]$_.DeviceID; SizeGB = [math]::Round($_.Size / 1GB, 1); FreeGB = [math]::Round($_.FreeSpace / 1GB, 1) } })
        PhysicalDisks = @(Get-Try { Get-PhysicalDisk | ForEach-Object { [pscustomobject]@{ Name = [string]$_.FriendlyName; Media = [string]$_.MediaType; Health = [string]$_.HealthStatus } } } @())
        StoppedServices = @(Get-StoppedServices); Vms = $vms; VmError = $vmError; Copies = @(Get-CopyTasks); BackupTools = $tools; WindowsBackup = [string]$wsb }
    ConvertTo-Line $status
    "OK|$($vms.Count) machine(s) virtuelle(s), $($status.Copies.Count) copie(s) planifiée(s), $($status.StoppedServices.Count) service(s) arrêté(s)."
    if ($vmError) { "ATTENTION|Machines virtuelles illisibles : $vmError" }
}

# ---------------------------------------------------------------- Scripts personnels
function Invoke-CustomScript($A) {
    $script:shown = 0
    & ([scriptblock]::Create([string]$A.Code)) *>&1 | ForEach-Object {
        $kind = 'INFO'
        if ($_ -is [System.Management.Automation.ErrorRecord]) { $kind = 'ERREUR'; $text = "$($_.Exception.Message) (ligne $($_.InvocationInfo.ScriptLineNumber))" }
        elseif ($_ -is [System.Management.Automation.WarningRecord]) { $kind = 'ATTENTION'; $text = $_.Message }
        elseif ($_ -is [string] -or $_ -is [ValueType] -or $_ -is [System.Management.Automation.InformationRecord]) { $text = [string]$_ }
        else { $text = (@($_ | Select-Object * -ExcludeProperty PS*, Cim* | ForEach-Object { $_.PSObject.Properties } | Where-Object { $null -ne $_.Value -and "$($_.Value)" } | Select-Object -First 12 | ForEach-Object { "$($_.Name) = $($_.Value)" }) -join ' ; ') }
        foreach ($l in @($text -split "\r?\n" | Where-Object { $_.Trim() })) {
            $script:shown++
            if ($script:shown -le 400) { "$kind|$l" } elseif ($script:shown -eq 401) { 'ATTENTION|Plus de 400 lignes : la suite n''est pas affichée.' }
        }
    }
    'OK|Script terminé.'
}

function Invoke-AsSystem([string[]]$Functions, [string]$Call, [int]$Minutes) {
    # Windows Update refuse d'installer depuis une connexion réseau : une tâche planifiée jetable le fait sur place.
    $name = 'ParcToolkit-' + [guid]::NewGuid().ToString('N')
    $dir = Join-Path $env:SystemRoot $name
    New-AdminFolder $dir
    try {
        $code = (@($Functions | ForEach-Object { "function $_ {" + (Get-Item "function:$_").ScriptBlock.ToString() + "}" }) -join "`n") +
            "`n`$w = New-Object System.IO.StreamWriter '$dir\out.txt', `$false, (New-Object System.Text.UTF8Encoding `$false)`ntry { $Call | ForEach-Object { `$w.WriteLine([string]`$_) } } catch { `$w.WriteLine('ERREUR|' + `$_.Exception.Message) } finally { `$w.Close(); New-Item '$dir\fini' -ItemType File | Out-Null }"
        [System.IO.File]::WriteAllText("$dir\code.txt", $code, (New-Object System.Text.UTF8Encoding $false))
        $enc = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes("& ([scriptblock]::Create([System.IO.File]::ReadAllText('$dir\code.txt')))"))
        $null = Register-ScheduledTask -TaskName $name -User 'S-1-5-18' -RunLevel Highest -Force -ErrorAction Stop `
            -Action (New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $enc") `
            -Settings (New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes $Minutes))
        Start-ScheduledTask -TaskName $name -ErrorAction Stop
        $end = (Get-Date).AddMinutes($Minutes)
        while (-not (Test-Path -LiteralPath "$dir\fini") -and (Get-Date) -lt $end) { Start-Sleep -Seconds 2 }
        if (Test-Path -LiteralPath "$dir\fini") { [System.IO.File]::ReadAllLines("$dir\out.txt", [System.Text.Encoding]::UTF8) } else { "ERREUR|Toujours en cours après $Minutes minutes." }
    } finally {
        Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 500
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# ---------------------------------------------------------------- Windows Update
function Find-Updates([bool]$Upgrades) {
    $session = New-Object -ComObject Microsoft.Update.Session
    $session.ClientApplicationID = 'ParcToolkit'
    $r = $session.CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0 and Type='Software'")
    foreach ($u in @($r.Updates)) {
        # Passage à une nouvelle version de Windows : jamais proposé avec les mises à jour ordinaires.
        $isUpgrade = @($u.Categories | Where-Object { $_.CategoryID -eq '3689bdc8-b205-4af4-8d4a-a63924c5e9d5' }).Count -gt 0
        if ($isUpgrade -and -not $Upgrades) { continue }
        $u
    }
}

function Get-WindowsUpdates($A) {
    'INFO|Recherche des mises à jour Windows (1 à 5 minutes)...'
    $l = @(Find-Updates $false | ForEach-Object {
        [pscustomobject]@{ Id = [string]$_.Identity.UpdateID; Title = [string]$_.Title; Kb = (@($_.KBArticleIDs | ForEach-Object { "KB$_" }) -join ', ')
            SizeMB = [math]::Round($_.MaxDownloadSize / 1MB, 0); Severity = [string]$_.MsrcSeverity; Category = [string](@($_.Categories | ForEach-Object { $_.Name }) | Select-Object -First 1) } })
    ConvertTo-Line ([pscustomobject]@{ Kind = 'updates'; Items = $l })
    if ($l.Count) { "ATTENTION|$($l.Count) mise(s) à jour à installer." } else { 'OK|Windows est à jour.' }
}

function Install-UpdatesHere([string]$Ids) {
    $wanted = @($Ids -split ',' | Where-Object { $_ })
    $list = @(Find-Updates $false | Where-Object { -not $wanted.Count -or $wanted -contains $_.Identity.UpdateID })
    if (-not $list.Count) { 'OK|Rien à installer.'; return }
    $coll = New-Object -ComObject Microsoft.Update.UpdateColl
    foreach ($u in $list) { if (-not $u.EulaAccepted) { $u.AcceptEula() }; [void]$coll.Add($u) }
    $session = New-Object -ComObject Microsoft.Update.Session
    $d = $session.CreateUpdateDownloader(); $d.Updates = $coll
    $dr = $d.Download()
    if ($dr.ResultCode -gt 3) { "ERREUR|Téléchargement impossible (code $($dr.ResultCode), $('0x{0:X8}' -f $dr.HResult))."; return }
    $i = $session.CreateUpdateInstaller(); $i.Updates = $coll
    $ir = $i.Install()
    for ($n = 0; $n -lt $coll.Count; $n++) {
        $x = $ir.GetUpdateResult($n)
        if ($x.ResultCode -in 2, 3) { "OK|Installée : $($coll.Item($n).Title)" } else { "ERREUR|Échec ($('0x{0:X8}' -f $x.HResult)) : $($coll.Item($n).Title)" }
    }
    if ($ir.RebootRequired) { 'ATTENTION|Un redémarrage est nécessaire pour finir. Il n''est pas lancé automatiquement.' }
}

function Install-WindowsUpdates($A) {
    $ids = @($A.Ids | Where-Object { $_ -match '^[0-9a-fA-F-]{36}$' }) -join ','
    'INFO|Installation des mises à jour Windows (peut dépasser une heure)...'
    if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18') { Install-UpdatesHere $ids }
    else { Invoke-AsSystem @('Find-Updates', 'Install-UpdatesHere') "Install-UpdatesHere '$ids'" 170 }
}

# ---- Réveil par le réseau
function Send-Wake($A) {
    # Un réveil ne traverse pas les routeurs : il part de ce poste, sur chacune de ses cartes réseau.
    $macs = @($A.Macs | Where-Object { $_ -match '^([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}$' -and $_ -notmatch '^(00[:-]?){6}$|^(FF[:-]?){6}$' } | Select-Object -Unique)
    if (-not $macs.Count) { 'ERREUR|Aucune adresse MAC valable.'; return }
    $sent = 0
    foreach ($n in [System.Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()) {
        if ($n.OperationalStatus -ne 'Up' -or $n.NetworkInterfaceType -in 'Loopback', 'Tunnel', 'Ppp') { continue }
        foreach ($u in $n.GetIPProperties().UnicastAddresses) {
            if ($u.Address.AddressFamily -ne 'InterNetwork' -or $u.Address.ToString() -like '169.254.*') { continue }
            $ip = $u.Address.GetAddressBytes(); $mask = $u.IPv4Mask.GetAddressBytes()
            $all = [byte[]](0..3 | ForEach-Object { $ip[$_] -bor (255 - $mask[$_]) })
            $udp = $null
            try {
                $udp = New-Object System.Net.Sockets.UdpClient (New-Object System.Net.IPEndPoint $u.Address, 0)
                $udp.EnableBroadcast = $true
                foreach ($m in $macs) {
                    $b = [byte[]]($m -split '[:-]' | ForEach-Object { [Convert]::ToByte($_, 16) })
                    $packet = [byte[]](@(255) * 6 + $b * 16)
                    foreach ($to in (New-Object System.Net.IPAddress (, $all)), [System.Net.IPAddress]::Broadcast) {
                        foreach ($again in 1, 2) { [void]$udp.Send($packet, $packet.Length, (New-Object System.Net.IPEndPoint $to, 9)) }
                    }
                }
                $sent++
            } catch { "INFO|Carte « $($n.Name) » ignorée : $($_.Exception.Message)" } finally { if ($udp) { $udp.Close() } }
        }
    }
    if ($sent) { "OK|Signal de réveil envoyé pour $($macs.Count) carte(s) réseau, depuis $env:COMPUTERNAME." } else { 'ERREUR|Aucune carte réseau n''a pu envoyer le signal.' }
}

function Enable-WakeOnLan($A) {
    $done = @()
    foreach ($n in @(Get-NetAdapter -Physical -ErrorAction SilentlyContinue | Where-Object { [string]$_.PhysicalMediaType -notmatch '802\.11|Bluetooth|Wireless' })) {
        try {
            $p = Get-NetAdapterPowerManagement -Name $n.Name -ErrorAction Stop
            if ([string]$p.WakeOnMagicPacket -eq 'Unsupported') { "INFO|$($n.InterfaceDescription) : réveil non pris en charge par la carte ou son pilote."; continue }
            if ([string]$p.WakeOnMagicPacket -ne 'Enabled') { Set-NetAdapterPowerManagement -Name $n.Name -WakeOnMagicPacket Enabled -NoRestart -ErrorAction Stop }
            $id = [string]$n.PnPDeviceID
            foreach ($k in 'MSPower_DeviceWakeEnable', 'MSNdis_DeviceWakeOnMagicPacketOnly') {
                Get-CimInstance -Namespace root/wmi -ClassName $k -ErrorAction SilentlyContinue | Where-Object { $id -and $_.InstanceName -like "$([WildcardPattern]::Escape($id))*" } |
                    ForEach-Object { if ($k -eq 'MSPower_DeviceWakeEnable') { $_.Enable = $true } else { $_.EnableWakeOnMagicPacketOnly = $true }; Set-CimInstance -InputObject $_ -ErrorAction Stop }
            }
            $done += [string]$n.InterfaceDescription
        } catch { "ATTENTION|$($n.InterfaceDescription) : $($_.Exception.Message)" }
    }
    # Avec le démarrage rapide, un PC « éteint » dort à moitié et beaucoup de cartes n'écoutent plus.
    Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -Value 0 -Type DWord -ErrorAction Stop
    'OK|Démarrage rapide de Windows désactivé.'
    if ($done.Count) { "OK|Réveil autorisé : $($done -join ', '). Pris en compte au prochain redémarrage." ; 'INFO|Le réveil doit aussi être permis dans le BIOS du PC (« Wake on LAN ») : l''application ne peut pas le vérifier.' }
    else { 'ATTENTION|Aucune carte réseau filaire compatible sur ce poste : il ne pourra pas être réveillé.' }
}

function Disable-Sleep($A) {
    $exe = "$env:SystemRoot\System32\powercfg.exe"
    foreach ($o in 'standby-timeout-ac', 'hibernate-timeout-ac') { $out = (& $exe /change $o 0 2>&1 | Out-String).Trim(); if ($LASTEXITCODE -ne 0) { "ERREUR|powercfg : $out"; return } }
    'OK|Plus de mise en veille sur secteur. Sur batterie, rien n''est changé.'
}

function Clear-DnsCache($A) { Clear-DnsClientCache; 'OK|Cache DNS vidé.' }

function Update-GroupPolicy($A) {
    $out = (cmd.exe /c 'echo N| gpupdate.exe /force /wait:120 2>&1' | Out-String) -replace '\s+', ' '
    if ($LASTEXITCODE -eq 0) { 'OK|Stratégies de groupe actualisées.' } else { "ERREUR|gpupdate a terminé avec le code $LASTEXITCODE. $out" }
}

function Clear-PrintQueue($A) {
    Stop-Service Spooler -Force -ErrorAction Stop
    try {
        $f = @(Get-ChildItem "$env:SystemRoot\System32\spool\PRINTERS" -File -ErrorAction SilentlyContinue)
        $f | Remove-Item -Force -ErrorAction SilentlyContinue
    } finally { Start-Service Spooler -ErrorAction Stop }
    "OK|File d'impression vidée ($($f.Count) fichier(s)), spouleur redémarré."
}

function Repair-WindowsFiles($A) {
    'INFO|DISM : réparation de l''image Windows (10 à 30 minutes)...'
    $r = Repair-WindowsImage -Online -RestoreHealth -NoRestart -ErrorAction Stop
    if ($r.ImageHealthState -eq 'Healthy') { 'OK|Image Windows saine.' } else { "ATTENTION|État de l'image : $($r.ImageHealthState)" }
    'INFO|SFC : vérification des fichiers système...'
    $null = & "$env:SystemRoot\System32\sfc.exe" /scannow 2>&1
    if ($LASTEXITCODE -eq 0) { 'OK|SFC terminé.' } else { "ATTENTION|SFC a terminé avec le code $LASTEXITCODE. Détails sur le poste : C:\Windows\Logs\CBS\CBS.log" }
}

function Send-UserMessage($A) {
    $text = ([string]$A.Text) -replace '["\r\n]', ' '
    $out = (& "$env:SystemRoot\System32\msg.exe" '*' '/TIME:3600' $text 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -eq 0) { 'OK|Message affiché.' } else { "ERREUR|Message non affiché (aucune session ouverte, ou Windows Famille). $out" }
}

function Restart-Poste($A) {
    $min = [math]::Max(1, [math]::Min(1440, [int]$A.Minutes))
    $text = ([string]$A.Text) -replace '["\r\n]', ' '
    $out = (& "$env:SystemRoot\System32\shutdown.exe" /r /t ($min * 60) /c $text 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -eq 0) { "OK|Redémarrage prévu dans $min minute(s)." } else { "ERREUR|$out" }
}

function Stop-PosteRestart($A) {
    $out = (& "$env:SystemRoot\System32\shutdown.exe" /a 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -eq 0) { 'OK|Redémarrage annulé.' } elseif ($LASTEXITCODE -eq 1116) { 'ATTENTION|Aucun redémarrage n''était prévu.' } else { "ERREUR|$out" }
}

$ParcActions = @('Get-ServerStatus', 'Install-AnyDesk', 'Get-Inventory', 'Get-Health', 'Set-RemoteDesktop', 'Get-ServiceList', 'Get-ProcessList', 'Set-ServiceState', 'Stop-OneProcess', 'Show-RecentErrors',
    'Clear-TempFiles', 'Clear-DnsCache', 'Update-GroupPolicy', 'Clear-PrintQueue', 'Repair-WindowsFiles', 'Send-UserMessage', 'Restart-Poste', 'Stop-PosteRestart',
    'Install-Package', 'Uninstall-Software', 'Invoke-CustomScript', 'Get-WindowsUpdates', 'Install-WindowsUpdates', 'Send-Wake', 'Enable-WakeOnLan', 'Disable-Sleep')

function Invoke-ParcAction([string]$Computer, [string]$Action, [string]$ArgsJson) {
    $ProgressPreference = 'SilentlyContinue'
    $ErrorActionPreference = 'Continue'
    try {
        if ($ParcActions -notcontains $Action) { throw "Action inconnue : $Action" }
        & $Action (ConvertFrom-Json -InputObject $ArgsJson)
    } catch { "ERREUR|$($_.Exception.Message)" }
    'END|'
}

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

function Clear-TempFiles($A) {
    $days = [math]::Max(1, [int]$A.Days)
    $simulate = [bool]$A.Simulate
    $limit = (Get-Date).AddDays(-$days)
    $roots = @("$env:SystemRoot\Temp")
    $roots += @(Get-CimInstance Win32_UserProfile -Filter 'Special=FALSE' | ForEach-Object { Join-Path $_.LocalPath 'AppData\Local\Temp' })
    $link = [System.IO.FileAttributes]::ReparsePoint
    $count = 0; $bytes = [long]0; $kept = 0
    foreach ($root in $roots) {
        $dir = New-Object System.IO.DirectoryInfo $root
        if (-not $dir.Exists -or ($dir.Attributes -band $link)) { continue }
        $stack = New-Object System.Collections.Stack
        $stack.Push($dir)
        while ($stack.Count) {
            $d = $stack.Pop()
            try { $entries = @($d.GetFileSystemInfos()) } catch { continue }
            foreach ($e in $entries) {
                # Les liens ne sont jamais suivis : ils pourraient mener hors du dossier temporaire.
                if ($e.Attributes -band $link) { continue }
                if ($e -is [System.IO.DirectoryInfo]) { $stack.Push($e); continue }
                if ($e.LastWriteTime -ge $limit -or $e.CreationTime -ge $limit) { continue }
                $len = $e.Length
                if (-not $simulate) { try { $e.Delete() } catch { $kept++; continue } }
                $count++; $bytes += $len
            }
        }
    }
    $size = '{0:N1} Mo' -f ($bytes / 1MB)
    if ($simulate) { "OK|$count fichier(s) temporaire(s) de plus de $days jours, $size récupérables. Rien n'a été supprimé." }
    else { "OK|$count fichier(s) supprimé(s), $size récupérés ($kept en cours d'utilisation, conservés)." }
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

$ParcActions = @('Get-Inventory', 'Get-Health', 'Set-RemoteDesktop', 'Get-ServiceList', 'Get-ProcessList', 'Set-ServiceState', 'Stop-OneProcess', 'Show-RecentErrors',
    'Clear-TempFiles', 'Clear-DnsCache', 'Update-GroupPolicy', 'Clear-PrintQueue', 'Repair-WindowsFiles', 'Send-UserMessage', 'Restart-Poste', 'Stop-PosteRestart')

function Invoke-ParcAction([string]$Computer, [string]$Action, [string]$ArgsJson) {
    $ProgressPreference = 'SilentlyContinue'
    $ErrorActionPreference = 'Continue'
    try {
        if ($ParcActions -notcontains $Action) { throw "Action inconnue : $Action" }
        & $Action (ConvertFrom-Json -InputObject $ArgsJson)
    } catch { "ERREUR|$($_.Exception.Message)" }
    'END|'
}

# Parc.Local.ps1 - actions lancées depuis le poste d'administration.
# Chaque fonction écrit des lignes « NIVEAU|texte » dans le pipeline.

function Test-TcpPort([string]$Name, [int]$Port, [int]$TimeoutMs = 1500) {
    $client = New-Object System.Net.Sockets.TcpClient
    try {
        $h = $client.BeginConnect($Name, $Port, $null, $null)
        if (-not $h.AsyncWaitHandle.WaitOne($TimeoutMs)) { return $false }
        $client.EndConnect($h)
        return $true
    } catch { return $false } finally { $client.Close() }
}

function Get-SmbPort([string]$Name, [int]$TimeoutMs = 1500) {
    # PsExec passe par le partage de fichiers : port 445, ou 139 (NetBIOS) que Windows essaie aussi.
    foreach ($port in 445, 139) { if (Test-TcpPort $Name $port $TimeoutMs) { return $port } }
    return 0
}

function Get-AdComputers($Computer, $A) {
    'INFO|Lecture des ordinateurs dans l''Active Directory...'
    $s = [adsisearcher]'(&(objectCategory=computer)(!(userAccountControl:1.2.840.113556.1.4.803:=2)))'
    $s.PageSize = 500
    if ($A.SearchBase) { $s.SearchRoot = [adsi]("LDAP://" + $A.SearchBase) }
    [void]$s.PropertiesToLoad.AddRange(@('name', 'operatingsystem', 'distinguishedname', 'description', 'lastlogontimestamp'))
    $list = @(foreach ($r in $s.FindAll()) {
        $p = $r.Properties
        $dn = [string]($p['distinguishedname'] | Select-Object -First 1)
        $last = ''
        if ($p['lastlogontimestamp'].Count) { $last = [DateTime]::FromFileTime([long]$p['lastlogontimestamp'][0]).ToString('yyyy-MM-dd') }
        [pscustomobject]@{
            Name        = [string]($p['name'] | Select-Object -First 1)
            Os          = [string]($p['operatingsystem'] | Select-Object -First 1)
            Ou          = (@([regex]::Matches($dn, 'OU=((?:\\.|[^,])+)') | ForEach-Object { $_.Groups[1].Value }) -join ' < ')
            Description = [string]($p['description'] | Select-Object -First 1)
            LastLogon   = $last
        }
    })
    "OK|$($list.Count) ordinateur(s) actif(s) dans l'annuaire."
    'JSON|' + (ConvertTo-Json -InputObject ([pscustomobject]@{ Kind = 'ad'; Computers = @($list | Sort-Object Name) }) -Depth 4 -Compress)
}

function Test-Poste($Computer, $A) {
    $ip = ''; $ping = $false; $user = ''; $state = 'Hors ligne'; $rdp = $false
    try { $ip = [string]([System.Net.Dns]::GetHostAddresses($Computer) | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | Select-Object -First 1) } catch { }
    if ((($Computer -split '\.')[0]) -ieq $env:COMPUTERNAME) {
        $state = 'Prêt'
        $user = [string](Get-CimInstance Win32_ComputerSystem).UserName
    } elseif (-not $ip) {
        $state = 'Inconnu du DNS'
    } else {
        # WinRM est testé même si le ping est bloqué : beaucoup de pare-feu refusent le ping.
        if (Test-TcpPort $Computer 5985) {
            $state = 'WinRM fermé'
            $cim = $null
            try {
                $null = Test-WSMan -ComputerName $Computer -ErrorAction Stop
                $state = 'Accès refusé'
                $cim = New-CimSession -ComputerName $Computer -OperationTimeoutSec 10 -ErrorAction Stop
                $user = [string](Get-CimInstance -CimSession $cim -ClassName Win32_ComputerSystem -ErrorAction Stop).UserName
                $state = 'Prêt'
            } catch { } finally { if ($cim) { Remove-CimSession $cim } }
        } else {
            try { $ping = (New-Object System.Net.NetworkInformation.Ping).Send($Computer, 800).Status -eq 'Success' } catch { }
            # Une réponse au ping seul ne prouve pas que c'est ce poste : le DNS peut donner une adresse reprise par un autre appareil.
            if (Get-SmbPort $Computer) { $state = 'WinRM fermé' } elseif ($ping) { $state = 'Ping seulement' }
        }
    }
    # Joignable vraiment depuis ce PC : un pare-feu peut bloquer le Bureau à distance même s'il est activé.
    if (@('Hors ligne', 'Inconnu du DNS') -notcontains $state) { $rdp = Test-TcpPort $Computer 3389 1000 }
    'JSON|' + (ConvertTo-Json -InputObject ([pscustomobject]@{ Kind = 'test'; State = $state; Ip = $ip; User = $user; Rdp = $rdp }) -Compress)
}

function Get-WinRmScript([string]$Mode, [string[]]$Addresses) {
    if ($Mode -eq 'Disable') {
        return @'
$ErrorActionPreference = 'Stop'
if ((Get-CimInstance Win32_OperatingSystem).ProductType -ne 1) { Write-Output 'Serveur : WinRM laisse actif.'; exit 3 }
Disable-PSRemoting -Force -WarningAction SilentlyContinue
Get-NetFirewallRule -Name 'WINRM-HTTP-In-TCP*' -ErrorAction SilentlyContinue | Disable-NetFirewallRule
Stop-Service WinRM -Force
Set-Service WinRM -StartupType Manual
Write-Output 'WinRM desactive.'
'@
    }
    $list = (@($Addresses) | ForEach-Object { "'$_'" }) -join ','
    $script = @'
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Version.Major -lt 10) { Write-Output 'Windows trop ancien.'; exit 4 }
Enable-PSRemoting -Force -SkipNetworkProfileCheck -WarningAction SilentlyContinue | Out-Null
Set-Service WinRM -StartupType Automatic
$addr = @(__LIST__)
if ($addr.Count) {
    try { Get-NetFirewallRule -Name 'WINRM-HTTP-In-TCP*' | Set-NetFirewallRule -RemoteAddress $addr }
    catch { Get-NetFirewallRule -Name 'WINRM-HTTP-In-TCP*' | Disable-NetFirewallRule -ErrorAction SilentlyContinue; exit 5 }
}
Write-Output ('Service WinRM : ' + (Get-Service WinRM).Status)
'@
    return $script.Replace('__LIST__', $list)
}

function Invoke-PsExec([string]$Computer, [string]$PsExec, [string]$Script, [int]$Minutes = 3) {
    $enc = [Convert]::ToBase64String([System.Text.Encoding]::Unicode.GetBytes("`$ProgressPreference='SilentlyContinue';" + $Script))
    $psi = New-Object System.Diagnostics.ProcessStartInfo $PsExec
    $psi.Arguments = "\\$Computer -accepteula -nobanner -n 20 -s -h powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -OutputFormat Text -EncodedCommand $enc"
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    $out = $p.StandardOutput.ReadToEndAsync()
    $err = $p.StandardError.ReadToEndAsync()
    if (-not $p.WaitForExit($Minutes * 60000)) { try { $p.Kill() } catch { }; throw "PsExec n'a pas répondu en $Minutes minutes." }
    [pscustomobject]@{ Code = $p.ExitCode; Out = ([string]$out.Result).Trim(); Err = ([string]$err.Result).Trim() }
}

function Invoke-CoreByPsExec([string]$Computer, [string]$PsExec, [string]$Core, [string]$Action, [string]$ArgsJson, [int]$Minutes = 6) {
    $name = 'ParcToolkit-' + [guid]::NewGuid().ToString('N')
    $dir = "\\$Computer\ADMIN$\$name"
    # Dossier fermé dès sa création : seuls SYSTEM et les administrateurs y ont accès, car son contenu est exécuté en SYSTEM.
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm('D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
    [void][System.IO.Directory]::CreateDirectory($dir, $acl)
    try {
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [System.IO.File]::WriteAllText("$dir\code.txt", $Core, $utf8)
        # Les paramètres peuvent contenir un mot de passe et le partage de fichiers n'est pas forcément chiffré :
        # le fichier l'est donc, avec une clé à usage unique transmise par le canal chiffré de PsExec.
        $aes = [System.Security.Cryptography.Aes]::Create()
        $plain = $utf8.GetBytes($ArgsJson)
        [System.IO.File]::WriteAllBytes("$dir\args.bin", $aes.CreateEncryptor().TransformFinalBlock($plain, 0, $plain.Length))
        $script = @'
$d = Join-Path $env:SystemRoot '__NAME__'
$u = New-Object System.Text.UTF8Encoding $false
$w = New-Object System.IO.StreamWriter "$d\out.txt", $false, $u
try {
    . ([scriptblock]::Create([System.IO.File]::ReadAllText("$d\code.txt", $u)))
    $c = [System.IO.File]::ReadAllBytes("$d\args.bin"); Remove-Item -LiteralPath "$d\args.bin" -Force
    $aes = [System.Security.Cryptography.Aes]::Create()
    $json = $u.GetString($aes.CreateDecryptor([Convert]::FromBase64String('__KEY__'), [Convert]::FromBase64String('__IV__')).TransformFinalBlock($c, 0, $c.Length))
    Invoke-ParcAction -Computer $env:COMPUTERNAME -Action '__ACTION__' -ArgsJson $json | ForEach-Object { $w.WriteLine([string](([string]$_) -replace '[\r\n]+', ' ')) }
} finally { $w.Close() }
'@
        $script = $script.Replace('__NAME__', $name).Replace('__ACTION__', ($Action -replace '[^A-Za-z0-9-]', '')).Replace('__KEY__', [Convert]::ToBase64String($aes.Key)).Replace('__IV__', [Convert]::ToBase64String($aes.IV))
        $r = Invoke-PsExec $Computer $PsExec $script $Minutes
        if (Test-Path -LiteralPath "$dir\out.txt") { [System.IO.File]::ReadAllLines("$dir\out.txt", $utf8) }
        else { "ERREUR|PsExec a terminé avec le code $($r.Code), sans résultat. $($r.Err)" }
    } finally {
        try { [System.IO.Directory]::Delete($dir, $true) } catch { "ATTENTION|Dossier temporaire à supprimer sur le poste : C:\Windows\$name" }
    }
}

function Send-Payload([string]$Computer, [string[]]$Files, $Session) {
    # Dossier réservé aux administrateurs, supprimé après l'action.
    $name = 'ParcToolkit-' + [guid]::NewGuid().ToString('N')
    $sddl = 'D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)'
    if ($Computer -eq '.') { $dir = Join-Path $env:SystemRoot $name }
    elseif (Get-SmbPort $Computer 3000) { $dir = "\\$Computer\ADMIN$\$name" }
    elseif ($Session) {
        Invoke-Command -Session $Session -ScriptBlock { param($n, $s) $a = New-Object System.Security.AccessControl.DirectorySecurity; $a.SetSecurityDescriptorSddlForm($s); [void][System.IO.Directory]::CreateDirectory((Join-Path $env:SystemRoot $n), $a) } -ArgumentList $name, $sddl -ErrorAction Stop
        $root = Invoke-Command -Session $Session -ScriptBlock { $env:SystemRoot }
        foreach ($f in $Files) { Copy-Item -ToSession $Session -LiteralPath $f -Destination "$root\$name\" -ErrorAction Stop }
        return [pscustomobject]@{ Name = $name; Dir = $null }
    } else { throw 'Copie impossible : partage de fichiers fermé (445 et 139).' }
    $acl = New-Object System.Security.AccessControl.DirectorySecurity
    $acl.SetSecurityDescriptorSddlForm($sddl)
    [void][System.IO.Directory]::CreateDirectory($dir, $acl)
    try { foreach ($f in $Files) { [System.IO.File]::Copy($f, (Join-Path $dir ([System.IO.Path]::GetFileName($f)))) } }
    catch { [System.IO.Directory]::Delete($dir, $true); throw }
    return [pscustomobject]@{ Name = $name; Dir = $dir }
}

function Remove-Payload($Payload, $Session) {
    for ($i = 0; $i -lt 5; $i++) {
        try {
            if ($Payload.Dir) { [System.IO.Directory]::Delete($Payload.Dir, $true) }
            else { Invoke-Command -Session $Session -ScriptBlock { param($n) [System.IO.Directory]::Delete((Join-Path $env:SystemRoot $n), $true) } -ArgumentList $Payload.Name -ErrorAction Stop }
            return
        } catch { Start-Sleep -Seconds 2 }
    }
    "ATTENTION|Dossier temporaire à supprimer sur le poste : C:\Windows\$($Payload.Name)"
}

function Set-WinRmState($Computer, $A, [string]$Mode) {
    if ($Computer -notmatch '^[A-Za-z0-9][A-Za-z0-9.\-]{0,253}$') { "ERREUR|Nom de poste invalide : $Computer"; return }
    $addr = @($A.Addresses | Where-Object { $_ })
    foreach ($x in $addr) {
        if ($x -notmatch '^\d{1,3}(\.\d{1,3}){3}(/\d{1,2})?$') { "ERREUR|Adresse d'administration invalide : $x"; return }
    }
    $port = Get-SmbPort $Computer 3000
    if (-not $port) {
        $alive = $false
        try { $alive = (New-Object System.Net.NetworkInformation.Ping).Send($Computer, 800).Status -eq 'Success' } catch { }
        if ($alive) { 'ERREUR|L''adresse répond au ping, mais les ports 445 et 139 sont fermés : soit le pare-feu du poste (Windows ou antivirus) les bloque, soit le DNS est périmé et cette adresse appartient à un autre appareil. PsExec ne peut pas se connecter.' }
        else { 'ERREUR|Poste éteint ou injoignable : aucune réponse au ping ni sur les ports 445 et 139.' }
        return
    }
    "INFO|Connexion par PsExec (port $port)..."
    $r = Invoke-PsExec $Computer $A.PsExec (Get-WinRmScript $Mode $addr)
    if ($r.Out) { "INFO|$($r.Out)" }
    if ($r.Code -eq 3 -and $Mode -eq 'Disable') { 'ATTENTION|Ce poste est un serveur : WinRM n''a pas été désactivé.'; return }
    if ($r.Code -eq 4) { 'ERREUR|Windows 7 ou 8 : non pris en charge. Rien n''a été modifié sur le poste.'; return }
    if ($r.Code -eq 5) { 'ERREUR|Le pare-feu n''a pas pu être limité à vos adresses : l''accès WinRM a été refermé par sécurité.'; return }
    if ($r.Code -ne 0) {
        "ERREUR|PsExec a terminé avec le code $($r.Code). $($r.Err) Causes fréquentes : compte sans droits administrateur sur le poste, partage ADMIN$ fermé, antivirus."
        return
    }
    if ($Mode -eq 'Disable') { 'OK|WinRM désactivé.'; 'JSON|{"Kind":"test","State":"WinRM fermé","Ip":"","User":"","Rdp":false}'; return }
    try { $null = Test-WSMan -ComputerName $Computer -ErrorAction Stop }
    catch { 'ERREUR|WinRM est bien activé sur le poste, mais le port 5985 reste bloqué. Avec ESET Endpoint Security : règle entrante TCP 5985 depuis ce PC. Sinon, vérifiez les adresses dans Réglages. En attendant, les actions peuvent passer par PsExec.'; return }
    'OK|WinRM actif et vérifié.'
    Test-Poste $Computer $A
}

function Enable-WinRm($Computer, $A) { Set-WinRmState $Computer $A 'Enable' }
function Disable-WinRm($Computer, $A) { Set-WinRmState $Computer $A 'Disable' }

function New-Search([string]$Base, [string]$Filter, [string]$Scope, [string[]]$Attributes) {
    $q = New-Object System.DirectoryServices.Protocols.SearchRequest
    $q.DistinguishedName = $Base; $q.Filter = $Filter; $q.Scope = $Scope
    # Un par un : passée au constructeur, PowerShell transforme la liste en un seul mot et l'annuaire ne renvoie rien.
    foreach ($x in $Attributes) { [void]$q.Attributes.Add($x) }
    return $q
}

function Get-EntryValues($Entry, [string]$Name) {
    # Les noms sont rangés en minuscules dans la réponse.
    $k = $Name.ToLowerInvariant()
    if ($Entry.Attributes.Contains($k)) { foreach ($v in $Entry.Attributes[$k].GetValues([string])) { [string]$v } }
}

# ---- Utilisateurs de l'annuaire (LDAP signé et chiffré, avec le compte qui lance l'application)
function Connect-Directory($A) {
    Add-Type -AssemblyName System.DirectoryServices.Protocols, System.DirectoryServices
    $server = [string]$A.Server
    # Le contrôleur principal connaît le premier les verrouillages et les nouveaux mots de passe.
    if (-not $server) { try { $server = [System.DirectoryServices.ActiveDirectory.Domain]::GetCurrentDomain().PdcRoleOwner.Name } catch { throw 'Aucun contrôleur de domaine joignable. Ce PC est-il dans le domaine et sur le réseau ?' } }
    $name, $port = $server -split ':', 2
    $id = if ($port) { New-Object System.DirectoryServices.Protocols.LdapDirectoryIdentifier $name, ([int]$port) } else { New-Object System.DirectoryServices.Protocols.LdapDirectoryIdentifier $name }
    $c = New-Object System.DirectoryServices.Protocols.LdapConnection $id
    $c.AuthType = 'Negotiate'
    $c.Timeout = [TimeSpan]::FromSeconds(60)
    $c.SessionOptions.ProtocolVersion = 3
    $c.SessionOptions.ReferralChasing = 'None'
    $c.SessionOptions.Signing = $true
    $c.SessionOptions.Sealing = $true
    $c.Bind()
    $base = [string]$A.Base
    if (-not $base) {
        $r = $c.SendRequest((New-Search '' '(objectClass=*)' 'Base' 'defaultNamingContext'))
        $base = [string](Get-EntryValues $r.Entries[0] 'defaultNamingContext')
        if (-not $base) { throw 'Le contrôleur de domaine n''a pas donné le nom de l''annuaire.' }
    }
    [pscustomobject]@{ Ldap = $c; Base = $base }
}

$UserAttributes = @('sAMAccountName', 'displayName', 'cn', 'mail', 'telephoneNumber', 'mobile', 'department', 'title', 'description', 'userAccountControl', 'msDS-User-Account-Control-Computed', 'lockoutTime',
    'pwdLastSet', 'lastLogonTimestamp', 'accountExpires', 'memberOf', 'adminCount', 'msDS-UserPasswordExpiryTimeComputed', 'whenCreated')

function ConvertTo-User($Entry) {
    $get = { param($n) [string](Get-EntryValues $Entry $n | Select-Object -First 1) }
    # 0 et le maximum d'un entier 64 bits veulent dire « jamais » dans l'annuaire.
    $day = { param($n, $f) $v = 0L; if ([long]::TryParse((& $get $n), [ref]$v) -and $v -gt 0 -and $v -lt 2650467743999999999) { [DateTime]::FromFileTime($v).ToString($f) } else { '' } }
    $uac = 0; [void][int]::TryParse((& $get 'userAccountControl'), [ref]$uac)
    $now = 0; [void][int]::TryParse((& $get 'msDS-User-Account-Control-Computed'), [ref]$now)
    $groups = @(foreach ($g in @(Get-EntryValues $Entry 'memberOf')) { if ($g -match '^[^=]+=((?:\\.|[^,\\])+)') { $Matches[1] -replace '\\([,+"\\<>;=#])', '$1' } })
    $dn = [string]$Entry.DistinguishedName
    [pscustomobject]@{
        Dn = $dn; Login = & $get 'sAMAccountName'; Name = $(if (& $get 'displayName') { & $get 'displayName' } else { & $get 'cn' })
        Mail = & $get 'mail'; Phone = (@((& $get 'telephoneNumber'), (& $get 'mobile')) | Where-Object { $_ }) -join ' / '
        Department = & $get 'department'; Title = & $get 'title'; Description = & $get 'description'
        Ou = (@([regex]::Matches($dn, 'OU=((?:\\.|[^,])+)') | ForEach-Object { $_.Groups[1].Value }) -join ' < ')
        Disabled = [bool]($uac -band 2); NeverExpires = [bool]($uac -band 0x10000); Locked = [bool]($now -band 0x10)
        PasswordExpired = [bool]($now -band 0x800000) -and -not ($uac -band 0x10000)
        MustChange = ((& $get 'pwdLastSet') -eq '0')
        PasswordSet = & $day 'pwdLastSet' 'yyyy-MM-dd'; PasswordExpires = $(if ($uac -band 0x10000) { '' } else { & $day 'msDS-UserPasswordExpiryTimeComputed' 'yyyy-MM-dd HH:mm' })
        LastLogon = & $day 'lastLogonTimestamp' 'yyyy-MM-dd'; AccountExpires = & $day 'accountExpires' 'yyyy-MM-dd'; LockedAt = & $day 'lockoutTime' 'yyyy-MM-dd HH:mm'
        Admin = ((& $get 'adminCount') -eq '1'); Groups = @($groups | Sort-Object)
    }
}

function Get-OneUser($Dir, [string]$Dn, [string]$Login) {
    $r = $Dir.Ldap.SendRequest((New-Search $Dn '(objectClass=user)' 'Base' $UserAttributes))
    if ($r.Entries.Count -ne 1) { throw 'Utilisateur introuvable : relisez l''annuaire.' }
    $u = ConvertTo-User $r.Entries[0]
    if (-not $Login -or $u.Login -ine $Login) { throw 'Ce compte a changé depuis la dernière lecture : relisez l''annuaire.' }
    return $u
}

function Get-DirectoryError($Exception) {
    $e = $Exception
    while ($e -and $e -isnot [System.DirectoryServices.Protocols.DirectoryOperationException] -and $e.InnerException) { $e = $e.InnerException }
    if ($e -is [System.DirectoryServices.Protocols.DirectoryOperationException] -and $e.Response) {
        $m = [string]$e.Response.ErrorMessage
        switch ([string]$e.Response.ResultCode) {
            'InsufficientAccessRights' { return 'Votre compte n''a pas le droit de faire cela sur cet utilisateur. Il faut une délégation dans l''Active Directory, ou un autre compte.' }
            { $_ -in 'UnwillingToPerform', 'ConstraintViolation' } { if ($m -match '52D|0000202F|0000001F|0000052') { return 'Mot de passe refusé par la stratégie du domaine : longueur, complexité, ou mot de passe déjà utilisé.' } }
            'NoSuchObject' { return 'Utilisateur introuvable : relisez l''annuaire.' }
        }
        return "Refusé par l'annuaire : $($e.Response.ResultCode). $m"
    }
    return [string]$e.Message
}

function Edit-User($Dir, [string]$Dn, [string]$Attribute, $Value) {
    $m = New-Object System.DirectoryServices.Protocols.DirectoryAttributeModification
    $m.Name = $Attribute; $m.Operation = 'Replace'; [void]$m.Add($Value)
    $q = New-Object System.DirectoryServices.Protocols.ModifyRequest
    $q.DistinguishedName = $Dn; [void]$q.Modifications.Add($m)
    [void]$Dir.Ldap.SendRequest($q)
}

function Get-AdUsers($Computer, $A) {
    'INFO|Lecture des utilisateurs dans l''Active Directory...'
    $dir = $null
    try {
        $dir = Connect-Directory $A
        $list = New-Object System.Collections.Generic.List[object]
        $page = New-Object System.DirectoryServices.Protocols.PageResultRequestControl 500
        do {
            $q = New-Search $dir.Base '(&(objectCategory=person)(objectClass=user)(sAMAccountName=*))' 'Subtree' $UserAttributes
            [void]$q.Controls.Add($page)
            $r = $dir.Ldap.SendRequest($q)
            foreach ($e in $r.Entries) { $list.Add((ConvertTo-User $e)) }
            $back = $r.Controls | Where-Object { $_ -is [System.DirectoryServices.Protocols.PageResultResponseControl] } | Select-Object -First 1
            $page.Cookie = if ($back) { $back.Cookie } else { New-Object byte[] 0 }
        } while ($page.Cookie.Length)
        "OK|$($list.Count) utilisateur(s) lu(s), dont $(@($list | Where-Object { $_.Locked }).Count) verrouillé(s)."
        'JSON|' + (ConvertTo-Json -InputObject ([pscustomobject]@{ Kind = 'users'; Users = @($list | Sort-Object Name) }) -Depth 4 -Compress)
    } catch { "ERREUR|$(Get-DirectoryError $_.Exception)" } finally { if ($dir) { $dir.Ldap.Dispose() } }
}

function Unlock-AdUser($Computer, $A) {
    $dir = $null
    try {
        $dir = Connect-Directory $A
        $u = Get-OneUser $dir $A.Dn $A.Login
        if ($u.Locked) {
            Edit-User $dir $A.Dn 'lockoutTime' '0'
            $u = Get-OneUser $dir $A.Dn $A.Login
            if ($u.Locked) { 'ERREUR|Le compte est de nouveau verrouillé : un appareil essaie sans doute un ancien mot de passe (téléphone, lecteur réseau, session oubliée).' } else { "OK|Compte $($u.Login) déverrouillé." }
        } else { "OK|Le compte $($u.Login) n'est pas verrouillé." }
        if ($u.Disabled) { 'ATTENTION|Ce compte est désactivé : l''utilisateur ne pourra pas ouvrir de session.' }
        'JSON|' + (ConvertTo-Json -InputObject ([pscustomobject]@{ Kind = 'user'; User = $u }) -Depth 4 -Compress)
    } catch { "ERREUR|$(Get-DirectoryError $_.Exception)" } finally { if ($dir) { $dir.Ldap.Dispose() } }
}

function Reset-AdPassword($Computer, $A) {
    $dir = $null
    try {
        if (-not $A.Password) { throw 'Aucun mot de passe reçu.' }
        $dir = Connect-Directory $A
        $u = Get-OneUser $dir $A.Dn $A.Login
        if ($u.Admin) { throw 'Compte administrateur, ou qui l''a été : son mot de passe ne se change pas d''ici. Utilisez la console Active Directory.' }
        if (-not $dir.Ldap.SessionOptions.Sealing) { throw 'Connexion à l''annuaire non chiffrée : mot de passe non envoyé.' }
        Edit-User $dir $A.Dn 'unicodePwd' ([System.Text.Encoding]::Unicode.GetBytes('"' + $A.Password + '"'))
        "OK|Mot de passe de $($u.Login) changé."
        # Le mot de passe est déjà changé : la suite ne doit pas faire croire à un échec complet.
        if ($A.MustChange) {
            if ($u.NeverExpires) { 'ATTENTION|Ce compte a l''option « Le mot de passe n''expire jamais » : Windows ne demandera pas de le changer.' }
            else { try { Edit-User $dir $A.Dn 'pwdLastSet' '0' } catch { "ATTENTION|Le changement à la prochaine ouverture de session n'a pas pu être demandé. $(Get-DirectoryError $_.Exception)" } }
        }
        if ($A.Unlock -and $u.Locked) { try { Edit-User $dir $A.Dn 'lockoutTime' '0'; 'OK|Compte déverrouillé.' } catch { "ATTENTION|Compte non déverrouillé. $(Get-DirectoryError $_.Exception)" } }
        if ($u.Disabled) { 'ATTENTION|Ce compte est désactivé : l''utilisateur ne pourra pas ouvrir de session.' }
        'JSON|' + (ConvertTo-Json -InputObject ([pscustomobject]@{ Kind = 'user'; User = (Get-OneUser $dir $A.Dn $A.Login) }) -Depth 4 -Compress)
    } catch { "ERREUR|$(Get-DirectoryError $_.Exception)" } finally { if ($dir) { $dir.Ldap.Dispose() } }
}

function Invoke-ParcAction([string]$Computer, [string]$Action, [string]$ArgsJson) {
    try {
        if (@('Get-AdComputers', 'Test-Poste', 'Enable-WinRm', 'Disable-WinRm', 'Get-AdUsers', 'Unlock-AdUser', 'Reset-AdPassword') -notcontains $Action) { throw "Action inconnue : $Action" }
        & $Action $Computer (ConvertFrom-Json -InputObject $ArgsJson)
    } catch { "ERREUR|$($_.Exception.Message)" }
    'END|'
}

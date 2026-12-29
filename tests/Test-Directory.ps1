# Essai réel de la partie Utilisateurs : un service d'annuaire Microsoft (AD LDS) jetable, le même protocole et les mêmes règles qu'un contrôleur de domaine.
# À lancer sur une machine de test seulement : il installe un rôle Windows et change la stratégie de verrouillage locale.
$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot '..\src\ParcToolkit\Scripts\Runner.ps1'
$script:failed = 0
Add-Type -AssemblyName System.DirectoryServices.Protocols, System.Security
function Run([string]$Action, $A = @{}) {
    $f = [System.IO.Path]::GetTempFileName()
    $A.Server = 'localhost:50389'; $A.Base = $base
    [System.IO.File]::WriteAllText($f, (ConvertTo-Json @{ Action = $Action; Computers = @('-'); Args = $A; Throttle = 1; ForceRemote = $false; PsExec = ''; ForcePsExec = $false; Files = @(); Minutes = 5 } -Depth 5))
    @(& powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $runner -RequestFile $f)
}
function Run2([string]$Action) { $keep = $script:base; $script:base = ''; try { Run $Action } finally { $script:base = $keep } }
function Check([string]$Name, $Lines, [scriptblock]$Test) {
    $ok = $false; try { $ok = [bool](& $Test) } catch { Write-Host $_ }
    if ($ok) { Write-Host "OK    $Name" } else { $script:failed++; Write-Host "ECHEC $Name"; $Lines | Select-Object -First 12 | ForEach-Object { Write-Host "      $(([string]$_).Substring(0, [math]::Min(600, ([string]$_).Length)))" } }
}
function Json($Lines) { ConvertFrom-Json (($Lines | Where-Object { $_ -match '^PTK\|[^|]*\|JSON\|' } | Select-Object -First 1) -split '\|', 4)[3] }
function Protect-Text([string]$t) { [Convert]::ToBase64String([System.Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($t), [Text.Encoding]::ASCII.GetBytes('ParcToolkit'), 'CurrentUser')) }

$base = 'O=Essai'
[void](Install-WindowsFeature ADLDS -IncludeManagementTools)
$answer = Join-Path $env:TEMP 'ptk-lds.txt'
# L'installation échoue parfois sans raison sur les machines de compilation : trois essais.
foreach ($name in 'PTK', 'PTK2', 'PTK3') {
    $service = "ADAM_$name"
    Set-Content $answer @"
[ADAMInstall]
InstallType=Unique
InstanceName=$name
LocalLDAPPortToListenOn=50389
LocalSSLPortToListenOn=50636
NewApplicationPartitionToCreate="$base"
ShowOrHideProgressGUI=Hide
"@
    $p = Start-Process "$env:SystemRoot\ADAM\adaminstall.exe" "/quiet /answer:$answer" -Wait -PassThru
    Write-Host "      info : annuaire jetable, code $($p.ExitCode), service $((Get-Service $service -ErrorAction SilentlyContinue).Status)"
    if ($p.ExitCode -eq 0) { break }
    Get-WinEvent -LogName "ADAM ($name)" -MaxEvents 4 -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "      info : $(($_.Message -replace '\s+', ' '))" }
    Start-Sleep -Seconds 20
}
if ($p.ExitCode) { Write-Host 'ECHEC installation de l''annuaire jetable'; exit 1 }
# Classe « user » de Microsoft pour AD LDS : elle peut ouvrir une session et se verrouiller comme dans un domaine
$o = & "$env:SystemRoot\System32\ldifde.exe" -i -k -s localhost:50389 -c 'CN=Configuration,DC=X' '#ConfigurationNamingContext' -j $env:TEMP -f "$env:SystemRoot\ADAM\MS-User.LDF" 2>&1
Write-Host "      info : schéma, code $LASTEXITCODE"

$ldap = New-Object System.DirectoryServices.Protocols.LdapConnection 'localhost:50389'
$ldap.AuthType = 'Negotiate'; $ldap.SessionOptions.ProtocolVersion = 3; $ldap.SessionOptions.Signing = $true; $ldap.SessionOptions.Sealing = $true; $ldap.Bind()
function Add-Entry([string]$Dn, [hashtable]$Values) {
    $r = New-Object System.DirectoryServices.Protocols.AddRequest; $r.DistinguishedName = $Dn
    foreach ($k in $Values.Keys) { [void]$r.Attributes.Add((New-Object System.DirectoryServices.Protocols.DirectoryAttribute $k, $Values[$k])) }
    [void]$ldap.SendRequest($r)
}
# Les deux champs d'Active Directory qui manquent à ce schéma
$q = New-Object System.DirectoryServices.Protocols.SearchRequest; $q.Filter = '(objectClass=*)'; $q.Scope = 'Base'
$root = $ldap.SendRequest($q).Entries[0]
$schema = [string]$root.Attributes['schemanamingcontext'][0]
Add-Entry "CN=SAM-Account-Name,$schema" @{ objectClass = 'attributeSchema'; attributeID = '1.2.840.113556.1.4.221'; lDAPDisplayName = 'sAMAccountName'; attributeSyntax = '2.5.5.12'; oMSyntax = '64'; isSingleValued = 'TRUE'; searchFlags = '1' }
Add-Entry "CN=Admin-Count,$schema" @{ objectClass = 'attributeSchema'; attributeID = '1.2.840.113556.1.4.150'; lDAPDisplayName = 'adminCount'; attributeSyntax = '2.5.5.9'; oMSyntax = '2'; isSingleValued = 'TRUE' }
function Update-Schema { [void]$ldap.SendRequest((New-Object System.DirectoryServices.Protocols.ModifyRequest '', 'Add', 'schemaUpdateNow', '1')) }
Update-Schema
foreach ($a in 'sAMAccountName', 'adminCount') { [void]$ldap.SendRequest((New-Object System.DirectoryServices.Protocols.ModifyRequest "CN=User,$schema", 'Add', 'mayContain', $a)) }
Update-Schema
$first = 'Ess@i-' + [guid]::NewGuid().ToString('N').Substring(0, 10); $new = 'Mokira-4827-' + [guid]::NewGuid().ToString('N').Substring(0, 6)
# Une instance AD LDS n'annonce pas sa partition ; un contrôleur de domaine le fait toujours.
$ntds = [string]$root.Attributes['dsservicename'][0]
[void]$ldap.SendRequest((New-Object System.DirectoryServices.Protocols.ModifyRequest $ntds, 'Replace', 'msDS-DefaultNamingContext', $base))
# Ouvertures simples acceptées sur cette instance jetable seulement : elles servent à vérifier les mots de passe
$svc = "CN=Directory Service,CN=Windows NT,CN=Services,$([string]$root.Attributes['configurationnamingcontext'][0])"
$q = New-Object System.DirectoryServices.Protocols.SearchRequest; $q.DistinguishedName = $svc; $q.Filter = '(objectClass=*)'; $q.Scope = 'Base'; [void]$q.Attributes.Add('msDS-Other-Settings')
$set = @($ldap.SendRequest($q).Entries[0].Attributes['msds-other-settings'].GetValues([string]) | Where-Object { $_ -notlike 'RequireSecureSimpleBind=*' }) + 'RequireSecureSimpleBind=0'
$m = New-Object System.DirectoryServices.Protocols.DirectoryAttributeModification; $m.Name = 'msDS-Other-Settings'; $m.Operation = 'Replace'; $set | ForEach-Object { [void]$m.Add([string]$_) }
$r = New-Object System.DirectoryServices.Protocols.ModifyRequest; $r.DistinguishedName = $svc; [void]$r.Modifications.Add($m); [void]$ldap.SendRequest($r)
Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$service\Parameters" -Name LDAPServerIntegrity -Value 1 -Type DWord
$ldap.Dispose(); Restart-Service $service -Force; Start-Sleep -Seconds 5
$ldap = New-Object System.DirectoryServices.Protocols.LdapConnection 'localhost:50389'
$ldap.AuthType = 'Negotiate'; $ldap.SessionOptions.ProtocolVersion = 3; $ldap.SessionOptions.Signing = $true; $ldap.SessionOptions.Sealing = $true; $ldap.Bind()
$quoted = { param($t) , [Text.Encoding]::Unicode.GetBytes("`"$t`"") }
Add-Entry "OU=Compta (é),$base" @{ objectClass = 'organizationalUnit' }
Add-Entry "OU=Atelier,$base" @{ objectClass = 'organizationalUnit' }
$odd = "CN=Leroy\, Claire,OU=Compta (é),$base"      # nom avec virgule et accents : lecture et changement
$dn = "CN=Paul Simon,OU=Atelier,$base"               # nom simple : ouvertures de session réelles
foreach ($u in @(@($odd, 'c.leroy', 'Claire Leroy é'), @($dn, 'p.simon', 'Paul Simon'), @("CN=Admin,OU=Compta (é),$base", 'adm', 'Admin'))) {
    Add-Entry $u[0] @{ objectClass = 'user'; sAMAccountName = $u[1]; userPrincipalName = "$($u[1])@essai"; displayName = $u[2]; mail = "$($u[1])@exemple.be"; department = 'Comptabilité' }
    $m = New-Object System.DirectoryServices.Protocols.ModifyRequest $u[0], 'Replace', 'unicodePwd', (& $quoted $first); [void]$ldap.SendRequest($m)
    [void]$ldap.SendRequest((New-Object System.DirectoryServices.Protocols.ModifyRequest $u[0], 'Replace', 'msDS-UserAccountDisabled', 'FALSE'))
}
$m = New-Object System.DirectoryServices.Protocols.ModifyRequest "CN=Admin,OU=Compta (é),$base", 'Replace', 'adminCount', '1'; [void]$ldap.SendRequest($m)
foreach ($g in 'Accès VPN', 'Compta, écriture') { Add-Entry "CN=$($g -replace ',', '\,'),OU=Compta (é),$base" @{ objectClass = 'group'; member = $odd } }
1..620 | ForEach-Object { Add-Entry "CN=Test $_,OU=Compta (é),$base" @{ objectClass = 'user'; sAMAccountName = "test$_"; displayName = "Test $_" } }

function Test-Login([string]$Password) {
    $c = New-Object System.DirectoryServices.Protocols.LdapConnection 'localhost:50389'
    $c.AuthType = 'Basic'; $c.SessionOptions.ProtocolVersion = 3
    try { $c.Bind((New-Object System.Net.NetworkCredential $dn, $Password)); return $true } catch { $script:why = "$($_.Exception.InnerException.Message) $($_.Exception.InnerException.ServerErrorMessage)"; return $false } finally { $c.Dispose() }
}
function One($l, $Login = 'p.simon') { (Json $l).Users | Where-Object { $_.Login -eq $Login } }

$l = Run 'Get-AdUsers'
Check 'annuaire : tous les utilisateurs, au-delà d''une page de 500' $l { (Json $l).Users.Count -eq 623 -and $l[-1] -match 'DONE\|OK' }
(Json $l).Users | Where-Object { $_.Login -notlike 'test*' } | Select-Object -First 3 | ForEach-Object { Write-Host "      info : $(ConvertTo-Json $_ -Compress)" }
$x = (Run2 'Get-AdUsers'); Check 'annuaire : base trouvée toute seule' $x { (Json $x).Users.Count -eq 623 }
$u = One $l 'c.leroy'
Check 'annuaire : nom, service, dossier et groupes avec accents et virgules' ($u | Out-String) { $u.Name -eq 'Claire Leroy é' -and $u.Department -eq 'Comptabilité' -and $u.Ou -eq 'Compta (é)' -and $u.Groups.Count -eq 2 -and $u.Groups -contains 'Compta, écriture' -and $u.Groups -contains 'Accès VPN' -and -not $u.Locked -and $u.Title -eq '' -and $null -ne $u.Title -and $u.PasswordSet -eq (Get-Date).ToString('yyyy-MM-dd') }
$ok = Test-Login $first; Check 'ouverture avec le mot de passe de départ' $script:why { $ok }

[void](net accounts /lockoutthreshold:3 /lockoutduration:30 /lockoutwindow:30)
Restart-Service $service -Force; Start-Sleep -Seconds 5
1..5 | ForEach-Object { [void](Test-Login 'mauvais') }
$l = Run 'Get-AdUsers'; $u = One $l
Check 'compte verrouillé après des erreurs, vu dans la liste' ($u | Out-String) { $u.Locked -and $u.LockedAt -and -not (Test-Login $first) }
$l = Run 'Unlock-AdUser' @{ Dn = $dn; Login = 'autre' }
Check 'déverrouillage refusé si l''identifiant ne correspond plus' $l { $l[-1] -match 'DONE\|ERREUR' -and (One (Run 'Get-AdUsers')).Locked }
$l = Run 'Unlock-AdUser' @{ Dn = $dn; Login = 'p.simon' }
Check 'compte déverrouillé pour de vrai' $l { $l[-1] -match 'DONE\|OK' -and -not (Json $l).User.Locked -and (Test-Login $first) }

$l = Run 'Reset-AdPassword' @{ Dn = $dn; Login = 'p.simon'; Secret = (Protect-Text $new); MustChange = $false; Unlock = $false }
Check 'nouveau mot de passe accepté, ancien refusé' $l { $l[-1] -match 'DONE\|OK' -and (Test-Login $new) -and -not (Test-Login $first) }
Check 'mot de passe absent des résultats' $l { -not ($l -match [regex]::Escape($new)) }
1..5 | ForEach-Object { [void](Test-Login 'mauvais') }
$l = Run 'Reset-AdPassword' @{ Dn = $dn; Login = 'p.simon'; Secret = (Protect-Text "$new-2"); MustChange = $false; Unlock = $true }
Check 'nouveau mot de passe et déverrouillage ensemble' $l { ($l -match 'déverrouillé') -and (Test-Login "$new-2") }
[void](net accounts /minpwlen:12)
$l = Run 'Reset-AdPassword' @{ Dn = $dn; Login = 'p.simon'; Secret = (Protect-Text 'court'); MustChange = $false; Unlock = $false }
Check 'mot de passe trop court : refus expliqué, ancien gardé' $l { ($l -match 'stratégie du domaine') -and $l[-1] -match 'DONE\|ERREUR' -and (Test-Login "$new-2") }
$l = Run 'Reset-AdPassword' @{ Dn = $dn; Login = 'p.simon'; Secret = (Protect-Text "$new-3"); MustChange = $true; Unlock = $false }
Check 'à changer à la prochaine session' $l { (Json $l).User.MustChange -and $l[-1] -match 'DONE\|OK' }
$l = Run 'Reset-AdPassword' @{ Dn = $odd; Login = 'c.leroy'; Secret = (Protect-Text "$new-5"); MustChange = $false; Unlock = $false }
Check 'mot de passe changé pour un nom avec virgule et accents' $l { $l[-1] -match 'DONE\|OK' }
$l = Run 'Reset-AdPassword' @{ Dn = "CN=Admin,OU=Compta (é),$base"; Login = 'adm'; Secret = (Protect-Text "$new-4"); MustChange = $false; Unlock = $false }
Check 'compte administrateur protégé' $l { ($l -match 'administrateur') -and $l[-1] -match 'DONE\|ERREUR' }
$l = Run 'Unlock-AdUser' @{ Dn = "CN=Absent,$base"; Login = 'absent' }
Check 'utilisateur disparu : message clair' $l { ($l -match 'introuvable') -and $l[-1] -match 'DONE\|ERREUR' }

if ($script:failed) { Write-Host "$script:failed échec(s)"; exit 1 }
exit 0

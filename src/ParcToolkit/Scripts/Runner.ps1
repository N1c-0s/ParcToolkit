#Requires -Version 5.1
<#
    Runner.ps1 - point d'entrée appelé par ParcToolkit.exe.
    Exécute une action sur un ou plusieurs postes en parallèle et écrit une ligne par événement :
        PTK|<poste>|<INFO|OK|ATTENTION|ERREUR|JSON|START|VIA|DONE>|<texte>
    La demande arrive par un fichier JSON : aucune donnée ne passe par la ligne de commande.
#>
param([Parameter(Mandatory = $true)][string]$RequestFile)

$utf8 = New-Object System.Text.UTF8Encoding $false
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

function Write-Line([string]$Computer, [string]$Kind, [string]$Text) {
    [Console]::Out.WriteLine("PTK|$Computer|$Kind|" + ($Text -replace '[\r\n]+', ' '))
}

try {
    $req = ConvertFrom-Json -InputObject ([System.IO.File]::ReadAllText($RequestFile, $utf8))
    Remove-Item -LiteralPath $RequestFile -Force -ErrorAction SilentlyContinue
    # Un secret arrive chiffré pour le compte Windows qui l'a saisi : il n'est jamais en clair sur ce disque.
    if ($req.Args.Secret) {
        Add-Type -AssemblyName System.Security
        $plain = [System.Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($req.Args.Secret), [System.Text.Encoding]::ASCII.GetBytes('ParcToolkit'), 'CurrentUser')
        $req.Args.Secret = ''
        $req.Args | Add-Member -NotePropertyName Password -NotePropertyValue $utf8.GetString($plain) -Force
    }
    $core = [System.IO.File]::ReadAllText((Join-Path $here 'Parc.Core.ps1'), $utf8)
    $local = [System.IO.File]::ReadAllText((Join-Path $here 'Parc.Local.ps1'), $utf8)
    # Actions du moteur d'OfficeToolkit
    $officeActions = @('Get-ProfilesJson', 'Invoke-Diagnostic', 'Show-OfficeInstalls', 'Show-LicenseStatus', 'Show-OutlookDataFiles', 'Show-OutlookAddins', 'Show-WebDavDiagnostic', 'Stop-OfficeApps',
        'Reset-OutlookConfig', 'Clear-M365Identity', 'Reset-M365Licensing', 'Clear-TeamsCache', 'Clear-OfficeTempCache', 'Set-OfficeCachePolicy', 'Restart-WebClientService', 'Set-WebDavSizeLimit',
        'Start-OfficeUpdate', 'Start-OfficeRepair', 'Remove-OfficeComplete', 'Restore-LastBackup')
    if ($officeActions -contains [string]$req.Action) {
        $b64 = { param($n) [Convert]::ToBase64String([System.IO.File]::ReadAllBytes((Join-Path $here $n))) }
        $core += "`n`$OfficeCoreB64 = '$(& $b64 'Office.Core.ps1')'`n`$OfficeRemoveB64 = '$(& $b64 'Office.Remove.ps1')'`n" + [System.IO.File]::ReadAllText((Join-Path $here 'Office.Adapter.ps1'), $utf8)
    }
} catch {
    Write-Line '-' 'ERREUR' $_.Exception.Message
    Write-Line '-' 'DONE' 'ERREUR'
    exit 1
}

# Actions exécutées depuis le poste d'administration ; toutes les autres le sont sur le poste visé.
$localActions = @('Get-AdComputers', 'Test-Poste', 'Enable-WinRm', 'Disable-WinRm', 'Get-AdUsers', 'Unlock-AdUser', 'Reset-AdPassword')
$argsJson = ConvertTo-Json -InputObject $req.Args -Depth 5 -Compress
$queue = New-Object 'System.Collections.Concurrent.ConcurrentQueue[string]'

$worker = {
    param($Computer, $Action, $ArgsJson, $Code, $IsLocalAction, $ForceRemote, $Queue, $LocalCode, $PsExec, $ForcePsExec, $Minutes, [string[]]$Files)
    $ErrorActionPreference = 'Stop'
    $ProgressPreference = 'SilentlyContinue'
    $state = @{ Worst = 0; Ended = $false }
    # Le tour de ce poste est venu : avant, il attendait une place parmi les postes traités ensemble.
    $Queue.Enqueue("PTK|$Computer|START|")
    function Send([string]$Line) {
        $kind, $text = $Line -split '\|', 2
        if ($kind -eq 'END') { $state.Ended = $true; return }
        if (@('INFO', 'OK', 'ATTENTION', 'ERREUR', 'JSON') -notcontains $kind) { $kind = 'INFO'; $text = $Line }
        if ($kind -eq 'ERREUR') { $state.Worst = 2 } elseif ($kind -eq 'ATTENTION' -and $state.Worst -lt 1) { $state.Worst = 1 }
        $Queue.Enqueue("PTK|$Computer|$kind|" + (([string]$text) -replace '[\r\n]+', ' '))
    }
    $run = {
        param($code, $computer, $action, $argsJson)
        . ([scriptblock]::Create($code))
        Invoke-ParcAction -Computer $computer -Action $action -ArgsJson $argsJson
    }
    $session = $null
    # Secours sans WinRM : même code, lancé par PsExec ; le résultat revient par un fichier, lu puis supprimé.
    function Invoke-ByPsExec {
        . ([scriptblock]::Create($LocalCode))
        if (-not (Get-SmbPort $Computer 3000)) { throw 'WinRM et le partage de fichiers (445 et 139) sont fermés : aucun chemin vers ce poste.' }
        $Queue.Enqueue("PTK|$Computer|VIA|psexec")
        foreach ($l in @(Invoke-CoreByPsExec $Computer $PsExec $Code $Action $ArgsJson $Minutes)) { Send ([string]$l) }
    }
    $payload = $null
    try {
        if ($Files) { . ([scriptblock]::Create($LocalCode)) }
        # Le dossier d'arrivée n'est connu qu'après la copie : il remplace le repère @@DOSSIER@@ des paramètres.
        $short = ($Computer -split '\.')[0]
        if ($IsLocalAction -or ((-not $ForceRemote) -and $short -ieq $env:COMPUTERNAME)) {
            if ($Files) { $payload = Send-Payload '.' $Files $null; $ArgsJson = $ArgsJson.Replace('@@DOSSIER@@', $payload.Name) }
            & $run $Code $Computer $Action $ArgsJson | ForEach-Object { Send ([string]$_) }
        } elseif ($PsExec -and ($ForcePsExec -or -not (& { . ([scriptblock]::Create($LocalCode)); Test-TcpPort $Computer 5985 }))) {
            if ($Files) { $payload = Send-Payload $Computer $Files $null; $ArgsJson = $ArgsJson.Replace('@@DOSSIER@@', $payload.Name) }
            Invoke-ByPsExec
        } else {
            $opt = New-PSSessionOption -OpenTimeout 15000 -OperationTimeout 60000 -NoMachineProfile
            $session = New-PSSession -ComputerName $Computer -SessionOption $opt -ErrorAction Stop
            if ($Files) { $payload = Send-Payload $Computer $Files $session; $ArgsJson = $ArgsJson.Replace('@@DOSSIER@@', $payload.Name) }
            Invoke-Command -Session $session -ScriptBlock $run -ArgumentList $Code, $Computer, $Action, $ArgsJson -ErrorAction SilentlyContinue -ErrorVariable remoteErr |
                ForEach-Object { Send ([string]$_) }
        }
        if (-not $state.Ended) {
            $why = if ($remoteErr) { [string]$remoteErr[0].Exception.Message } else { 'réponse incomplète du poste' }
            Send "ERREUR|Action interrompue : $why"
        }
    } catch {
        $m = [string]$_.Exception.Message
        $hint = ''
        if ($m -match 'Acc.s refus|Access is denied|0x80070005') { $hint = 'Accès refusé : votre compte n''est pas administrateur de ce poste, ou l''application n''est pas lancée avec le bon compte. ' }
        elseif ($m -match 'TrustedHosts|Kerberos') { $hint = 'Authentification Kerberos impossible : utilisez le nom du poste dans le domaine, pas son adresse IP. ' }
        elseif ($_.Exception -is [System.Management.Automation.Remoting.PSRemotingTransportException]) { $hint = 'Poste injoignable par WinRM. ' }
        Send "ERREUR|$hint$m"
    } finally {
        if ($payload) { foreach ($l in @(Remove-Payload $payload $session)) { Send ([string]$l) } }
        if ($session) { Remove-PSSession $session -ErrorAction SilentlyContinue }
        $Queue.Enqueue("PTK|$Computer|DONE|" + @('OK', 'ATTENTION', 'ERREUR')[$state.Worst])
    }
}

function Clear-Queue {
    $line = $null
    while ($queue.TryDequeue([ref]$line)) { [Console]::Out.WriteLine($line) }
}

$throttle = [Math]::Max(1, [Math]::Min(32, [int]$req.Throttle))
$pool = [runspacefactory]::CreateRunspacePool(1, $throttle)
$pool.Open()
$isLocalAction = $localActions -contains [string]$req.Action
$code = if ($isLocalAction) { $local } else { $core }
$jobs = @(foreach ($c in @($req.Computers)) {
    $ps = [powershell]::Create()
    $ps.RunspacePool = $pool
    [void]$ps.AddScript($worker).AddArgument([string]$c).AddArgument([string]$req.Action).AddArgument($argsJson).AddArgument($code).AddArgument($isLocalAction).AddArgument([bool]$req.ForceRemote).AddArgument($queue).AddArgument($local).AddArgument([string]$req.PsExec).AddArgument([bool]$req.ForcePsExec).AddArgument([Math]::Max(3, [int]$req.Minutes)).AddArgument([string[]]@($req.Files | Where-Object { $_ }))
    [pscustomobject]@{ Computer = [string]$c; Ps = $ps; Handle = $ps.BeginInvoke() }
})
while (@($jobs | Where-Object { -not $_.Handle.IsCompleted }).Count -gt 0) {
    Clear-Queue
    Start-Sleep -Milliseconds 80
}
foreach ($j in $jobs) {
    try { [void]$j.Ps.EndInvoke($j.Handle) } catch { Write-Line $j.Computer 'ERREUR' $_.Exception.Message }
    $j.Ps.Dispose()
}
Clear-Queue
$pool.Close()

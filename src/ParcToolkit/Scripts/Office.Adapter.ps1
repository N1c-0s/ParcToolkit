# Office.Adapter.ps1 - branche le moteur d'OfficeToolkit (copié sans modification) sur ParcToolkit.
# Ajouté à la suite de Parc.Core.ps1 ; $OfficeCoreB64 et $OfficeRemoveB64 sont fournis par Runner.ps1.

function Get-ConnectedSid {
    # Session Bureau à distance comprise : propriétaire de l'explorateur Windows.
    foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'")) {
        $s = [string](Invoke-CimMethod -InputObject $p -MethodName GetOwnerSid).Sid
        if ($s -match '^S-1-(5-21|12-1)-') { return $s }
    }
    return ''
}

function Invoke-ParcAction([string]$Computer, [string]$Action, [string]$ArgsJson) {
    $ProgressPreference = 'SilentlyContinue'
    $ErrorActionPreference = 'Continue'
    $utf8 = [System.Text.Encoding]::UTF8
    try {
        $A = ConvertFrom-Json -InputObject $ArgsJson
        # Sauvegardes et journaux : dossier réservé aux administrateurs, car la restauration le relit en compte système.
        $officeRoot = Join-Path $env:ProgramFiles 'ParcToolkit\Office'
        New-AdminFolder $officeRoot
        $quoted = "'" + $officeRoot.Replace("'", "''") + "'"
        if ($Action -eq 'Remove-OfficeComplete') {
            $file = Join-Path $officeRoot 'Remove-OfficeComplete.ps1'
            $code = $utf8.GetString([Convert]::FromBase64String($OfficeRemoveB64)).TrimStart([char]0xFEFF).Replace("'C:\OfficeToolkit'", $quoted)
            [System.IO.File]::WriteAllText($file, $code, (New-Object System.Text.UTF8Encoding $true))
            $start = Get-Date
            $mode = if ($A.Args.Simulation) { '-Simulation' } else { '-Force' }
            "INFO|Désinstallation d'Office ($(if ($A.Args.Simulation) { 'simulation' } else { 'réelle, 10 à 60 minutes' }))..."
            $p = Start-Process powershell.exe -ArgumentList "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$file`" $mode" -WindowStyle Hidden -PassThru
            $null = $p.Handle; $p.WaitForExit()
            Remove-Item -LiteralPath $file -Force -ErrorAction SilentlyContinue
            $log = Get-ChildItem $officeRoot -Filter 'Desinstallation_*.log' | Where-Object { $_.LastWriteTime -ge $start } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
            if ($log) {
                foreach ($l in [System.IO.File]::ReadAllLines($log.FullName, $utf8)) {
                    if ($l -notmatch '^\S+ \[(\w+)\] (.*)$') { continue }
                    $k = $Matches[1]; $t = $Matches[2]
                    if ($k -eq 'SIMULATION') { "INFO|[Simulation] $t" } elseif (@('OK', 'ATTENTION', 'ERREUR') -contains $k) { "$k|$t" } else { "INFO|$t" }
                }
            } else { "ERREUR|Le script n'a laissé aucun journal (code $($p.ExitCode))." }
            if ($p.ExitCode -eq 3010) { 'ATTENTION|Redémarrage nécessaire pour finir.' }
            'END|'; return
        }

        . ([scriptblock]::Create($utf8.GetString([Convert]::FromBase64String($OfficeCoreB64)).TrimStart([char]0xFEFF).Replace("'C:\OfficeToolkit'", $quoted)))

        # Trois actions adaptées au travail à distance, sans fenêtre à l'écran.
        function Start-OfficeRepair([string]$Type) {
            $exe = Join-Path $env:CommonProgramFiles 'Microsoft Shared\ClickToRun\OfficeClickToRun.exe'
            if (-not (Test-Path -LiteralPath $exe)) { Write-Log 'Office n''est pas une installation Click-to-Run : réparation impossible d''ici.' 'ERREUR'; return }
            $c = Get-C2RConfig
            $platform = if ($c.Platform) { $c.Platform } else { 'x64' }
            $culture = if ($c.ClientCulture) { $c.ClientCulture } else { 'fr-fr' }
            Write-Log "Réparation en cours ($Type)..."
            $p = Start-Process -FilePath $exe -ArgumentList "scenario=Repair platform=$platform culture=$culture forceappshutdown=True RepairType=$Type DisplayLevel=False" -PassThru
            $null = $p.Handle; $p.WaitForExit()
            if ($p.ExitCode -eq 0) { Write-Log 'Réparation terminée.' 'OK' } else { Write-Log "La réparation a terminé avec le code $($p.ExitCode)." 'ERREUR' }
        }
        function Start-OfficeUpdate {
            $exe = Join-Path $env:CommonProgramFiles 'Microsoft Shared\ClickToRun\OfficeC2RClient.exe'
            if (-not (Test-Path -LiteralPath $exe)) { Write-Log 'Office n''est pas une installation Click-to-Run.' 'ERREUR'; return }
            Write-Log "Version actuelle : $((Get-C2RConfig).VersionToReport)"
            Start-Process -FilePath $exe -ArgumentList '/update user displaylevel=False forceappshutdown=True'
            Start-Sleep -Seconds 5
            Write-Log 'Mise à jour lancée en arrière-plan. Refaites l''inventaire plus tard pour voir la nouvelle version.' 'OK'
        }
        function Clear-OfficeTempCache {
            if (-not (Assert-Target)) { return }
            $l = Join-Path $Script:Target.Path 'AppData\Local\Microsoft'
            Stop-OfficeApps
            $backup = New-BackupFolder 'CacheOffice'
            Backup-RenameFolder -Path (Join-Path $l 'Office\16.0\OfficeFileCache') -BackupDir $backup
            # Suppression sans jamais suivre un lien : ces dossiers appartiennent à l'utilisateur.
            $r = Remove-OldFiles @((Join-Path $l 'Windows\INetCache\Content.MSO'), (Join-Path $l 'Windows\INetCache\Content.Word')) (Get-Date) $false
            Write-Log "Content.MSO et Content.Word : $($r.Count) fichier(s) supprimé(s)." 'OK'
        }

        $sid = [string]$A.Sid
        if ($sid -eq 'connecte') {
            $sid = Get-ConnectedSid
            if (-not $sid) { 'ERREUR|Aucun utilisateur connecté : ouvrez la fiche du poste et choisissez l''utilisateur.'; 'END|'; return }
        }
        $h = @{}
        if ($A.Args) { foreach ($p in $A.Args.PSObject.Properties) { $h[$p.Name] = $p.Value } }
        Invoke-EngineAction -Action $Action -Sid $sid -Inputs @() -Arguments $h -AllowDelete $false 6>&1 | ForEach-Object {
            $t = [string]$_
            if ($t -match '(?s)^OTK\|(\w+)\|(.*)$') { "$($Matches[1])|$($Matches[2])" } elseif ($t.Trim()) { "INFO|$t" }
        }
    } catch { "ERREUR|$($_.Exception.Message)" }
    'END|'
}

# Real install / upgrade / uninstall / reinstall test of the Aquitera MSI. Self-elevates (one UAC prompt).
# Put AquiteraGameBoosterUltimate-0.2.0-x64.msi and a 0.2.1 build (same wixproj, -p:ProductVersion=0.2.1) next to this script.
# Leaves 0.2.0 installed at the end. Results: results.txt next to the script.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Requesting administrator rights (UAC)...'
    $p = Start-Process powershell.exe -Verb RunAs -Wait -PassThru -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`""
    Write-Host "Elevated test finished (exit $($p.ExitCode)). Results:"
    Get-Content (Join-Path $here 'results.txt')
    exit $p.ExitCode
}

$out = Join-Path $here 'results.txt'
Set-Content $out "MSI test $(Get-Date -Format s)" -Encoding UTF8
function Log($m) { Add-Content $out $m -Encoding UTF8 }
$failures = 0
function Check($name, [bool]$ok, $detail = '') { if ($ok) { Log "PASS  $name $detail" } else { Log "FAIL  $name $detail"; $script:failures++ } }

$dir = 'C:\Program Files\Aquitera\Game Booster Ultimate'
$exe = Join-Path $dir 'AquiteraGameBooster.exe'
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Aquitera Game Booster Ultimate.lnk'
$data = Join-Path $env:LOCALAPPDATA 'Aquitera\GameBooster'
function DataHash { if (Test-Path $data) { ((Get-ChildItem $data -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join ';').GetHashCode() } else { 'none' } }
function Arp { Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue | Where-Object DisplayName -eq 'Aquitera Game Booster Ultimate' }
function Msi($argList, $logName) {
    $p = Start-Process msiexec.exe -ArgumentList ($argList + @('/qn', '/norestart', '/l*v', "`"$(Join-Path $here $logName)`"")) -Wait -PassThru
    return $p.ExitCode
}
function CheckInstalled($version, $label) {
    $arp = @(Arp)
    Check "${label}: one Add/Remove Programs entry" ($arp.Count -eq 1) "(found $($arp.Count))"
    if ($arp.Count -ge 1) { Check "${label}: DisplayVersion $version" ($arp[0].DisplayVersion -eq $version) "($($arp[0].DisplayVersion))"; Check "${label}: icon registered" ([bool](Get-ChildItem 'HKLM:\SOFTWARE\Classes\Installer\Products' | Where-Object { (Get-ItemProperty $_.PSPath).ProductName -eq 'Aquitera Game Booster Ultimate' -and (Test-Path (Get-ItemProperty $_.PSPath).ProductIcon) })) }
    Check "${label}: exe present" (Test-Path $exe)
    $n = @(Get-ChildItem $dir -Recurse -File -ErrorAction SilentlyContinue).Count
    Check "${label}: 273 files installed" ($n -eq 273) "($n)"
    Check "${label}: Start menu shortcut" (Test-Path $lnk)
}

$v020 = Join-Path $here 'AquiteraGameBoosterUltimate-0.2.0-x64.msi'
$v021 = Join-Path $here 'AquiteraGameBoosterUltimate-0.2.1-x64.msi'
$before = DataHash
Log "user data fingerprint before: $before"

try {
    Log '--- 1. Install 0.2.0'
    $c = Msi @('/i', "`"$v020`"") 'install-020.log'; Check 'install exit code' ($c -in 0, 3010) "($c)"
    CheckInstalled '0.2.0' 'after install'

    Log '--- 2. Downgrade protection is not triggered by same version; upgrade to 0.2.1'
    $c = Msi @('/i', "`"$v021`"") 'upgrade-021.log'; Check 'upgrade exit code' ($c -in 0, 3010) "($c)"
    CheckInstalled '0.2.1' 'after upgrade'

    Log '--- 3. Downgrade to 0.2.0 must be refused'
    $c = Msi @('/i', "`"$v020`"") 'downgrade-020.log'; Check 'downgrade refused (exit 1603)' ($c -eq 1603) "($c)"
    CheckInstalled '0.2.1' 'after refused downgrade'

    Log '--- 4. Uninstall'
    $c = Msi @('/x', "`"$v021`"") 'uninstall-021.log'; Check 'uninstall exit code' ($c -in 0, 3010) "($c)"
    Check 'after uninstall: no ARP entry' (@(Arp).Count -eq 0)
    Check 'after uninstall: install folder removed' (-not (Test-Path $dir))
    Check 'after uninstall: Aquitera folder removed' (-not (Test-Path 'C:\Program Files\Aquitera'))
    Check 'after uninstall: shortcut removed' (-not (Test-Path $lnk))
    Check 'after uninstall: user data untouched' ((DataHash) -eq $before)

    Log '--- 5. Final install of 0.2.0 (left installed)'
    $c = Msi @('/i', "`"$v020`"") 'install-final.log'; Check 'final install exit code' ($c -in 0, 3010) "($c)"
    CheckInstalled '0.2.0' 'final'
    Check 'final: user data untouched' ((DataHash) -eq $before)
} catch {
    Log "ERROR $($_.Exception.Message)"; $failures++
}
Log "=== $failures failure(s)"
exit $failures

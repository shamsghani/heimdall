# Requires elevated Administrator PowerShell (5.1+).
# Installs the official signed PawnIO kernel driver (optional, for opt-in native Intel CPU MSR telemetry)
# and configures its service to Manual / Demand-Start so it NEVER loads at boot unless enabled in Heimdall.
param(
    [string]$InstallerPath = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Test-IsAdministrator {
    $id = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($id)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Invoke-ScSafe([string[]]$ScArgs) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        $out = (& sc.exe @ScArgs 2>&1 | Out-String).Trim()
        return [PSCustomObject]@{ ExitCode = $LASTEXITCODE; Output = $out }
    }
    finally {
        $ErrorActionPreference = $prev
    }
}

if (-not (Test-IsAdministrator)) {
    Write-Error "install-pawnio.ps1 must be run from an elevated Administrator PowerShell."
    exit 1
}

$tempInstaller = $false
if ([string]::IsNullOrWhiteSpace($InstallerPath)) {
    $url = "https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe"
    $InstallerPath = Join-Path $env:TEMP "PawnIO_setup.exe"
    $tempInstaller = $true
    Write-Host "Downloading official PawnIO installer from:"
    Write-Host "  $url"
    Write-Host "Note: PawnIO is optional. Leaving 'PawnIO Intel CPU MSRs' OFF in Heimdall keeps the driver unloaded."
    Invoke-WebRequest -Uri $url -OutFile $InstallerPath -UseBasicParsing
}
elseif (-not (Test-Path -LiteralPath $InstallerPath)) {
    Write-Error "Installer not found: $InstallerPath"
    exit 1
}

try {
    Write-Host "Installing PawnIO silently from: $InstallerPath"
    $proc = Start-Process -FilePath $InstallerPath -ArgumentList @("-install", "-silent") -Wait -PassThru
    if ($proc.ExitCode -ne 0) {
        Write-Error "PawnIO installer exited with code $($proc.ExitCode)."
        exit $proc.ExitCode
    }

    Write-Host "Configuring PawnIO service as Manual (DEMAND_START) and stopping it..."
    $cfg = Invoke-ScSafe @("config", "PawnIO", "start=", "demand")
    Write-Host "  sc config -> exit $($cfg.ExitCode): $($cfg.Output)"

    $stop = Invoke-ScSafe @("stop", "PawnIO")
    Write-Host "  sc stop   -> exit $($stop.ExitCode): $($stop.Output)"

    $q = Invoke-ScSafe @("query", "PawnIO")
    $qc = Invoke-ScSafe @("qc", "PawnIO")
    Write-Host ""
    Write-Host "=== PAWNIO VERIFICATION ==="
    Write-Host $q.Output
    Write-Host $qc.Output
    Write-Host ""
    Write-Host "Done. PawnIO is installed in Manual (DEMAND_START) mode and stopped."
    Write-Host "Enable 'PawnIO Intel CPU MSRs' in Heimdall (06 // Settings) whenever you want native CPU MSR telemetry."
}
finally {
    if ($tempInstaller -and (Test-Path -LiteralPath $InstallerPath)) {
        Remove-Item -LiteralPath $InstallerPath -Force -ErrorAction SilentlyContinue
    }
}

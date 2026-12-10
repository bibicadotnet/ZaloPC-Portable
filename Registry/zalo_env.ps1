param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("Setup", "Cleanup", "Verify")]
    [string]$Mode
)

$ErrorActionPreference = "Stop"

$portableRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$dataRoot     = Join-Path $portableRoot "Data"
$backupRoot   = Join-Path $dataRoot ".host_backup"
$sessionFile  = Join-Path $dataRoot ".session_active"
$regFile      = Join-Path $PSScriptRoot "a.reg"
$regBackup    = Join-Path $backupRoot "vng.zalo.pc.reg"
$regKeyPath   = "HKCU\Software\vng.zalo.pc"
$regPsPath    = "HKCU:\Software\vng.zalo.pc"

$portableFiles = @(
    @{
        Host     = (Join-Path $env:APPDATA "zmeta.json")
        Portable = (Join-Path $dataRoot "Roaming\zmeta.json")
        Backup   = (Join-Path $backupRoot "zmeta.json")
    },
    @{
        Host     = (Join-Path $env:APPDATA "z_u.txt")
        Portable = (Join-Path $dataRoot "Roaming\z_u.txt")
        Backup   = (Join-Path $backupRoot "z_u.txt")
    }
)

$documentsDir = [Environment]::GetFolderPath("MyDocuments")
if ([string]::IsNullOrWhiteSpace($documentsDir)) {
    $documentsDir = Join-Path $env:USERPROFILE "Documents"
}

$junctions = @(
    @{ Link = (Join-Path $env:APPDATA "ZaloData");              Target = (Join-Path $dataRoot "Roaming\ZaloData") },
    @{ Link = (Join-Path $env:LOCALAPPDATA "ZaloPC");           Target = (Join-Path $dataRoot "Local\ZaloPC") },
    @{ Link = (Join-Path $documentsDir "Zalo Received Files");  Target = (Join-Path $dataRoot "Documents\Zalo Received Files") }
)

$currentSessionId = "$env:COMPUTERNAME|$env:USERNAME"

function Ensure-Directory {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        New-Item -ItemType Directory -Path $Path -Force | Out-Null
    }
}

function Test-IsReparsePoint {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if (-not $item) { return $false }
    return [bool]($item.Attributes -band [IO.FileAttributes]::ReparsePoint)
}

function Test-JunctionTarget {
    param([string]$Link, [string]$ExpectedTarget)
    if (-not (Test-IsReparsePoint $Link)) { return $false }
    $item = Get-Item -LiteralPath $Link -Force -ErrorAction SilentlyContinue
    $existingTarget = if ($item -and $item.Target) { ($item.Target | Select-Object -First 1) } else { $null }
    return ($existingTarget -and ($existingTarget.TrimEnd('\') -ieq $ExpectedTarget.TrimEnd('\')))
}

function Remove-JunctionOnly {
    param([string]$Path)
    if (-not (Test-IsReparsePoint $Path)) { return }
    [IO.Directory]::Delete($Path, $false)
}

function Invoke-WithRetry {
    param([scriptblock]$Action, [int]$Retries = 5, [int]$DelayMs = 500)
    for ($i = 0; $i -lt $Retries; $i++) {
        try {
            & $Action
            return
        } catch {
            if ($i -eq ($Retries - 1)) { throw }
            Start-Sleep -Milliseconds $DelayMs
        }
    }
}

function Wait-PortableAppExit {
    $appPrefix    = (Join-Path $portableRoot "App").TrimEnd('\') + '\'
    $zaloPcPrefix = (Join-Path $dataRoot "Local\ZaloPC").TrimEnd('\') + '\'
    while ($true) {
        $running = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
            $_.ExecutablePath -and (
                $_.ExecutablePath.StartsWith($appPrefix, [System.StringComparison]::OrdinalIgnoreCase) -or
                $_.ExecutablePath.StartsWith($zaloPcPrefix, [System.StringComparison]::OrdinalIgnoreCase)
            )
        }
        if (-not $running) { break }
        Start-Sleep -Milliseconds 500
    }
    Start-Sleep -Milliseconds 500
}

function Export-RegistryKey {
    param([string]$Key, [string]$OutFile)
    Ensure-Directory (Split-Path -Parent $OutFile)
    & reg.exe export $Key $OutFile /y | Out-Null
}

function Import-RegistryKey {
    param([string]$InFile)
    if (Test-Path -LiteralPath $InFile) {
        & reg.exe import $InFile | Out-Null
    }
}

function Delete-RegistryKey {
    param([string]$Key, [string]$PsPath)
    if (Test-Path -LiteralPath $PsPath) {
        & reg.exe delete $Key /f | Out-Null
    }
}

function Setup-Junction {
    param([string]$Link, [string]$Target)
    Ensure-Directory $Target
    Ensure-Directory (Split-Path -Parent $Link)

    if (Test-Path -LiteralPath $Link) {
        if (Test-JunctionTarget -Link $Link -ExpectedTarget $Target) {
            return
        }
        if (Test-IsReparsePoint $Link) {
            Invoke-WithRetry { Remove-JunctionOnly $Link }
        } else {
            $bakPath = "${Link}_bak"
            Invoke-WithRetry {
                if (Test-Path -LiteralPath $bakPath) {
                    Remove-Item -LiteralPath $bakPath -Recurse -Force
                }
                Move-Item -LiteralPath $Link -Destination $bakPath -Force
            }
        }
    }

    $mklinkOut = & cmd.exe /c "mklink /j `"$Link`" `"$Target`"" 2>&1
    if ($LASTEXITCODE -ne 0 -or -not (Test-JunctionTarget -Link $Link -ExpectedTarget $Target)) {
        throw "Failed to create junction '$Link' -> '$Target': $mklinkOut"
    }
}

function Cleanup-Junction {
    param([string]$Link)
    if (Test-IsReparsePoint $Link) {
        Invoke-WithRetry { Remove-JunctionOnly $Link }
    }
    $bakPath = "${Link}_bak"
    if ((-not (Test-Path -LiteralPath $Link)) -and (Test-Path -LiteralPath $bakPath)) {
        Invoke-WithRetry { Move-Item -LiteralPath $bakPath -Destination $Link -Force }
    }
}

function Invoke-Setup {
    Ensure-Directory $dataRoot
    Ensure-Directory (Join-Path $dataRoot "Roaming")
    Ensure-Directory $PSScriptRoot

    $isUncleanSameHost = $false
    if (Test-Path -LiteralPath $sessionFile) {
        $rawSession = Get-Content -LiteralPath $sessionFile -Raw -ErrorAction SilentlyContinue
        if ($rawSession -and ($rawSession.Trim() -eq $currentSessionId)) {
            $isUncleanSameHost = $true
        }
    }

    if ($isUncleanSameHost) {
        foreach ($pf in $portableFiles) {
            if (Test-Path -LiteralPath $pf.Host) {
                Copy-Item -LiteralPath $pf.Host -Destination $pf.Portable -Force
            }
        }
        if (Test-Path -LiteralPath $regPsPath) {
            Export-RegistryKey -Key $regKeyPath -OutFile $regFile
        }
    } else {
        Ensure-Directory $backupRoot

        foreach ($pf in $portableFiles) {
            if (Test-Path -LiteralPath $pf.Host) {
                Copy-Item -LiteralPath $pf.Host -Destination $pf.Backup -Force
                Remove-Item -LiteralPath $pf.Host -Force
            } else {
                Remove-Item -LiteralPath $pf.Backup -Force -ErrorAction SilentlyContinue
            }
            if (Test-Path -LiteralPath $pf.Portable) {
                Copy-Item -LiteralPath $pf.Portable -Destination $pf.Host -Force
            }
        }

        if (Test-Path -LiteralPath $regPsPath) {
            Export-RegistryKey -Key $regKeyPath -OutFile $regBackup
            Delete-RegistryKey -Key $regKeyPath -PsPath $regPsPath
        } else {
            Remove-Item -LiteralPath $regBackup -Force -ErrorAction SilentlyContinue
        }
        Import-RegistryKey -InFile $regFile
    }

    foreach ($j in $junctions) {
        Setup-Junction -Link $j.Link -Target $j.Target
    }

    Set-Content -LiteralPath $sessionFile -Value $currentSessionId -Encoding UTF8 -NoNewline
}

function Invoke-Cleanup {
    Wait-PortableAppExit

    Ensure-Directory (Join-Path $dataRoot "Roaming")
    foreach ($pf in $portableFiles) {
        if (Test-Path -LiteralPath $pf.Host) {
            Copy-Item -LiteralPath $pf.Host -Destination $pf.Portable -Force
            Remove-Item -LiteralPath $pf.Host -Force
        }
        if (Test-Path -LiteralPath $pf.Backup) {
            Move-Item -LiteralPath $pf.Backup -Destination $pf.Host -Force
        }
    }

    if (Test-Path -LiteralPath $regPsPath) {
        Export-RegistryKey -Key $regKeyPath -OutFile $regFile
        Delete-RegistryKey -Key $regKeyPath -PsPath $regPsPath
    }
    if (Test-Path -LiteralPath $regBackup) {
        Import-RegistryKey -InFile $regBackup
        Remove-Item -LiteralPath $regBackup -Force -ErrorAction SilentlyContinue
    }

    foreach ($j in $junctions) {
        Cleanup-Junction -Link $j.Link
    }

    # Clean up Zalo host leftovers (previously handled by yaP [AFTER])
    $startMenuLnk = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\Zalo.lnk"
    Remove-Item -LiteralPath $startMenuLnk -Force -ErrorAction SilentlyContinue
    Delete-RegistryKey -Key "HKCU\SOFTWARE\Classes\zalo" -PsPath "HKCU:\SOFTWARE\Classes\zalo"
    if (Test-Path -LiteralPath "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run") {
        Remove-ItemProperty -LiteralPath "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run" -Name "Zalo" -ErrorAction SilentlyContinue
    }

    Remove-Item -LiteralPath $sessionFile -Force -ErrorAction SilentlyContinue
}

function Invoke-Verify {
    foreach ($j in $junctions) {
        if (-not (Test-JunctionTarget -Link $j.Link -ExpectedTarget $j.Target)) {
            throw "Junction invalid: $($j.Link) -> $($j.Target)"
        }
    }
}

try {
    switch ($Mode) {
        "Setup"   { Invoke-Setup }
        "Cleanup" { Invoke-Cleanup }
        "Verify"  { Invoke-Verify }
    }
    exit 0
} catch {
    $errLog = Join-Path $dataRoot "last_error.log"
    Ensure-Directory $dataRoot
    "[$(Get-Date -Format 'o')] Mode=$Mode Error=$($_.Exception.Message)`n$($_.ScriptStackTrace)" | Set-Content -LiteralPath $errLog -Encoding UTF8
    Write-Error $_
    exit 1
}

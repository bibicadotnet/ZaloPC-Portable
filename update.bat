@echo off
setlocal enabledelayedexpansion

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$lines = Get-Content -LiteralPath '%~f0'; $idx = ($lines | Select-String -Pattern '^::PS_PAYLOAD::\s*$').LineNumber | Select-Object -Last 1; $c = ($lines[$idx..($lines.Count-1)]) -join [Environment]::NewLine; $tmp = Join-Path $env:TEMP ('zalo_update_payload_' + [guid]::NewGuid().ToString('N') + '.ps1'); Set-Content -LiteralPath $tmp -Value $c -Encoding UTF8; try { & $tmp '%~dp0' } finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }"

if exist "%~dp0update.bat.new" (
    move /y "%~dp0update.bat.new" "%~f0" >nul
    call "%~f0"
    exit /b
)

if errorlevel 1 (
    echo.
    echo update.bat exited with an error. See the output above.
    pause
)

exit /b

::PS_PAYLOAD::
param([string]$currentDir)
$ErrorActionPreference = "Stop"
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch {}

$repo    = "bibicadotnet/ZaloPC-Portable"
$appDir  = Join-Path $currentDir "App"
$exePath = Join-Path $appDir "Zalo.exe"
$apiUrl  = "https://api.github.com/repos/$repo/releases?per_page=100"

$tempDir = Join-Path $currentDir ("ZaloUpdateTemp_" + [guid]::NewGuid().ToString("N").Substring(0, 8))

function Remove-ItemSafe {
  param([string]$Path)
  if (-not (Test-Path $Path)) { return }
  for ($i = 0; $i -lt 5; $i++) {
    try {
      Remove-Item $Path -Recurse -Force -ErrorAction Stop
      return
    } catch {
      Start-Sleep -Milliseconds 800
    }
  }
  Write-Host "Warning: could not fully remove '$Path' (a file inside is locked). You can delete it manually later." -ForegroundColor Yellow
}

try {
  $webClient = New-Object System.Net.WebClient
  $webClient.Headers.Add("User-Agent", "ZaloPC-Portable-Updater")

  Get-ChildItem $currentDir -Directory -Filter "ZaloUpdateTemp*" -ErrorAction SilentlyContinue |
    ForEach-Object { Remove-ItemSafe $_.FullName }

  Write-Host ""
  Write-Host "ZaloPC Portable Updater"
  Write-Host "========================"
  Write-Host ""

  # --- Step -1: self-update update.bat ---
  # Downloads the latest update.bat from the repo. If it differs, the batch wrapper swaps it in and restarts.
  $selfPath = Join-Path $currentDir "update.bat"
  $selfNew  = $selfPath + ".new"
  $selfUrl  = "https://raw.githubusercontent.com/$repo/main/update.bat"
  try {
    if (Test-Path -LiteralPath $selfNew) { Remove-Item -LiteralPath $selfNew -Force }
    $webClient.DownloadFile($selfUrl, $selfNew)
    $remoteText = [IO.File]::ReadAllText($selfNew)
    $sane = $remoteText.Contains("::PS_PAYLOAD::") -and $remoteText.Contains("ZaloPC Portable Updater")
    $same = (Get-FileHash -LiteralPath $selfNew -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $selfPath -Algorithm SHA256).Hash
    if ($sane -and -not $same) {
      Write-Host "A newer update.bat was found. Applying it and restarting..." -ForegroundColor Yellow
      exit 0
    }
    Remove-Item -LiteralPath $selfNew -Force -ErrorAction SilentlyContinue
  } catch {
    Remove-Item -LiteralPath $selfNew -Force -ErrorAction SilentlyContinue
    Write-Host "Warning: could not check for a newer update.bat: $_" -ForegroundColor Yellow
  }

  # --- Unblock the package files (remove "downloaded from Internet" mark) ---
  # Otherwise Windows asks for confirmation when the launcher runs symlink_setup.bat / symlink_cleanup.bat.
  try {
    $unblockDirs = @($currentDir, (Join-Path $currentDir "Registry"))
    foreach ($d in $unblockDirs) {
      if (Test-Path -LiteralPath $d) {
        Get-ChildItem -LiteralPath $d -File -ErrorAction SilentlyContinue | Unblock-File -ErrorAction SilentlyContinue
      }
    }
  } catch {}

  # --- Step 0: verify the launcher (Zalo.exe in the root folder) ---
  # Something can overwrite it with the official Zalo stub (~760 KB), which crashes on start.
  # If the hash differs from the original (127 KB), restore the original from the repo.
  # NOTE: if Zalo.exe in the repo is ever replaced, update $launcherHash below.
  $launcherPath = Join-Path $currentDir "Zalo.exe"
  $launcherHash = "A69D6A69B680CDE41A8421DFF566B240C9CB3F0D4C0651F793CC326EA1B933E8"
  $launcherUrl  = "https://raw.githubusercontent.com/$repo/main/Zalo.exe"
  try {
    $launcherOk = (Test-Path -LiteralPath $launcherPath) -and ((Get-FileHash -LiteralPath $launcherPath -Algorithm SHA256).Hash -eq $launcherHash)
    if (-not $launcherOk) {
      $sizeKB = 0
      if (Test-Path -LiteralPath $launcherPath) { $sizeKB = [math]::Round((Get-Item -LiteralPath $launcherPath).Length / 1KB) }
      Write-Host "Launcher Zalo.exe was modified ($sizeKB KB). Restoring the original..." -ForegroundColor Yellow
      $tmpLauncher = Join-Path $env:TEMP ("zalo_launcher_" + [guid]::NewGuid().ToString("N") + ".exe")
      $webClient.DownloadFile($launcherUrl, $tmpLauncher)
      if ((Get-FileHash -LiteralPath $tmpLauncher -Algorithm SHA256).Hash -ne $launcherHash) {
        Remove-Item -LiteralPath $tmpLauncher -Force -ErrorAction SilentlyContinue
        throw "Downloaded launcher hash does not match."
      }
      if (Test-Path -LiteralPath $launcherPath) {
        Set-ItemProperty -LiteralPath $launcherPath -Name IsReadOnly -Value $false
        Copy-Item -LiteralPath $launcherPath -Destination ($launcherPath + ".replaced") -Force
      }
      Copy-Item -LiteralPath $tmpLauncher -Destination $launcherPath -Force
      Remove-Item -LiteralPath $tmpLauncher -Force -ErrorAction SilentlyContinue
      Write-Host "Launcher restored." -ForegroundColor Green
    }
    Set-ItemProperty -LiteralPath $launcherPath -Name IsReadOnly -Value $true
  } catch {
    Write-Host "Warning: could not verify/restore Zalo.exe launcher: $_" -ForegroundColor Yellow
  }
  Write-Host ""

  $currentVersion = if (Test-Path $exePath) { (Get-Item $exePath).VersionInfo.ProductVersion } else { "Not installed" }

  $releases = Invoke-RestMethod -Uri $apiUrl -Headers @{ "User-Agent" = "ZaloPC-Portable-Updater" }
  $latestRelease = $releases | Where-Object { $_.tag_name -like "Zalo-*" } | ForEach-Object {
    $vStr = $_.tag_name -replace '^Zalo-', ''
    if ($vStr -match '^\d+(\.\d+)+$') {
      [PSCustomObject]@{
        Release = $_
        Version = [System.Version]$vStr
      }
    }
  } | Sort-Object Version -Descending | Select-Object -First 1

  if (-not $latestRelease) { throw "Could not find any valid Zalo release on GitHub." }

  $latestVersion = $latestRelease.Version.ToString()
  $releaseObj = $latestRelease.Release
  $asset = $releaseObj.assets | Where-Object { $_.name -like "*.zip" } | Select-Object -First 1
  if (-not $asset) { throw "Could not find a .zip file in the latest release." }
  $downloadUrl = $asset.browser_download_url

  $currentShort = ($currentVersion -split '\.')[0..2] -join '.'

  Write-Host "Current version : $currentVersion" -ForegroundColor Yellow
  Write-Host "Latest version  : $latestVersion" -ForegroundColor Yellow
  Write-Host ""

  if ($currentVersion -eq "Not installed") {
    $promptMsg = "Do you want to install Zalo version ${latestVersion}? (y/N)"
  } else {
    try {
      $currentVerObj = [System.Version]$currentShort
      $latestVerObj = [System.Version]$latestVersion
      if ($currentVerObj -gt $latestVerObj) {
        $promptMsg = "Your version ($currentVersion) is newer than the version on GitHub ($latestVersion). Do you want to downgrade/reinstall to ${latestVersion}? (y/N)"
      } elseif ($currentVerObj -eq $latestVerObj) {
        $promptMsg = "Zalo is already at the latest version ($currentVersion). Do you want to reinstall? (y/N)"
      } else {
        $promptMsg = "Do you want to update Zalo from $currentVersion to ${latestVersion}? (y/N)"
      }
    } catch {
      $promptMsg = "Do you want to overwrite Zalo with version ${latestVersion}? (y/N)"
    }
  }

  $confirm = Read-Host $promptMsg
  if ($confirm -ne 'y' -and $confirm -ne 'Y') { exit }
  Write-Host ""

  function Get-PortableZalo {
    $root = $currentDir.TrimEnd('\') + '\'
    Get-CimInstance Win32_Process -Filter "Name='Zalo.exe'" -ErrorAction SilentlyContinue |
      Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase) }
  }

  if (Get-PortableZalo) {
    Write-Host "ZaloPC Portable is running." -ForegroundColor Yellow
    Write-Host "Please exit Zalo normally (tray icon -> Exit). Waiting up to 2 minutes..." -ForegroundColor Yellow
    $waited = 0
    while ((Get-PortableZalo) -and $waited -lt 120) { Start-Sleep -Seconds 1; $waited++ }
    if (Get-PortableZalo) {
      Write-Host "Zalo is still running. Please exit it and run this again." -ForegroundColor Red
      Write-Host ""
      Read-Host "Press Enter to exit"
      exit
    }
    # let the launcher finish its cleanup (junctions, registry)
    Start-Sleep -Seconds 2
  }

  New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
  $zipFile = Join-Path $tempDir "update.zip"
  $extractDir = Join-Path $tempDir "extracted"

  Write-Host "Downloading: $downloadUrl"
  $webClient.DownloadFile($downloadUrl, $zipFile)
  Expand-Archive -Path $zipFile -DestinationPath $extractDir -Force

  $topDirs = Get-ChildItem $extractDir -Directory
  $topFiles = Get-ChildItem $extractDir -File
  if ($topDirs.Count -eq 1 -and $topFiles.Count -eq 0) {
    $extractedRoot = $topDirs[0].FullName
  } else {
    $extractedRoot = $extractDir
  }

  if (-not (Test-Path (Join-Path $extractedRoot "Zalo.exe"))) {
    throw "Could not find Zalo.exe in the downloaded package."
  }

  if (-not (Test-Path $appDir)) { New-Item -ItemType Directory -Path $appDir -Force | Out-Null }

  robocopy $extractedRoot $appDir /MIR /R:2 /W:2 /NFL /NDL | Out-Null
  if ($LASTEXITCODE -ge 8) { throw "robocopy failed (exit code $LASTEXITCODE). Make sure Zalo is fully closed." }

  Remove-ItemSafe $tempDir

  $newVersion = if (Test-Path $exePath) { (Get-Item $exePath).VersionInfo.ProductVersion } else { "Unknown" }
  Write-Host ""
  if ((($newVersion -split '\.')[0..2] -join '.') -eq $latestVersion) {
    Write-Host "Update complete! Version: $newVersion" -ForegroundColor Green
  } else {
    Write-Host "Something may have gone wrong. Expected: $latestVersion, Actual: $newVersion" -ForegroundColor Yellow
  }

} catch {
  Write-Host "Error: $_" -ForegroundColor Red
}

Write-Host ""
Read-Host "Press Enter to exit"

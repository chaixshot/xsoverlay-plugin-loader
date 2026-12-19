[CmdletBinding()]
param()

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Windows.Forms

#region Logging & Console Helpers

$Esc = [char]27
$Colors = @{
    Reset       = "$Esc[0m"
    Cyan        = "$Esc[36m"
    Yellow      = "$Esc[33m"
    BrightAmber = "$Esc[38;5;208m"
    Green       = "$Esc[32m"
    Magenta     = "$Esc[35m"
    Red         = "$Esc[31m"
    Gray        = "$Esc[90m"
}

function Write-Log {
    param(
        [Parameter(Mandatory)]
        [string]$Message,

        [string]$Type,

        [System.ConsoleColor]$ForegroundColor
    )

    if ($PSBoundParameters.ContainsKey("ForegroundColor")) {
        [Console]::ForegroundColor = $ForegroundColor
    }

    $resolvedType = $Type
    if ($Message -match '\[(INFO|WARN|WARNING|ERROR|SUCCESS)\]') {
        $resolvedType = switch ($Matches[1].ToUpperInvariant()) {
            "INFO"    { "Info" }
            "WARN"    { "Warning" }
            "WARNING" { "Warning" }
            "ERROR"   { "Error" }
            "SUCCESS" { "Success" }
            default   { $Matches[1] }
        }
    }

    $cleanMessage = $Message `
        -replace '(?m)^\s*\d{2}:\d{2}:\d{2}\.\d{3}\s*', '' `
        -replace '\[(INFO|WARN|WARNING|ERROR|SUCCESS)\]', ''

    if ([string]::IsNullOrWhiteSpace($resolvedType)) {
        [Console]::Write("`n $cleanMessage")
    }
    else {
        $badgeColor = switch ($resolvedType) {
            "Success"     { $Colors.Green }
            "Warning"     { $Colors.Yellow }
            "Error"       { $Colors.Red }
            "Action"      { $Colors.Magenta }
            "Interactive" { $Colors.BrightAmber }
            default       { $Colors.Gray }
        }

        $label = if ($resolvedType -eq "Interactive") { ">> Interactive <<" } else { $resolvedType }
        [Console]::Write("`n ${badgeColor}[$label] $($Colors.Reset)$cleanMessage")
    }

    [Console]::ResetColor()
}

function Test-CommandExists {
    param([Parameter(Mandatory)][string]$Command)
    return [bool](Get-Command -Name $Command -ErrorAction SilentlyContinue)
}

function Wait-ForEnter {
    param([string]$Prompt = "Press [$($Colors.Yellow)Enter$($Colors.Reset)] to exit...")
    Write-Log -Message $Prompt -Type "Error"
    Read-Host | Out-Null
}

#endregion

#region Steam & Target Resolution

function Get-SteamRootPath {
    $registryKeys = @(
        @{ Path = "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam"; Name = "InstallPath" }
        @{ Path = "HKLM:\SOFTWARE\Valve\Steam"; Name = "InstallPath" }
        @{ Path = "HKCU:\Software\Valve\Steam"; Name = "SteamPath" }
        @{ Path = "HKCU:\Software\Valve\Steam"; Name = "InstallPath" }
    )

    foreach ($entry in $registryKeys) {
        if (-not (Test-Path -LiteralPath $entry.Path)) {
            continue
        }

        $props = Get-ItemProperty -Path $entry.Path -Name $entry.Name -ErrorAction SilentlyContinue
        $rawPath = $props.($entry.Name)
        if (-not [string]::IsNullOrWhiteSpace($rawPath)) {
            $normalized = ($rawPath -replace '/', '\').Trim()
            if (Test-Path -LiteralPath $normalized) {
                return $normalized
            }
        }
    }

    return $null
}

function Get-SteamLibraryPaths {
    param([Parameter(Mandatory)][string]$SteamRoot)

    $libraries = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    [void]$libraries.Add($SteamRoot)

    $vdfPath = Join-Path -Path $SteamRoot -ChildPath "steamapps\libraryfolders.vdf"
    if (Test-Path -LiteralPath $vdfPath) {
        foreach ($line in (Get-Content -LiteralPath $vdfPath -ErrorAction SilentlyContinue)) {
            if ($line -match '^\s*"path"\s+"([^"]+)"') {
                $libPath = ($Matches[1] -replace '\\\\', '\').Trim()
                if (-not [string]::IsNullOrWhiteSpace($libPath) -and (Test-Path -LiteralPath $libPath)) {
                    [void]$libraries.Add($libPath)
                }
            }
        }
    }

    return @($libraries)
}

function Get-XSOverlayInstallPath {
    $appId = "1173510"
    $steamRoot = Get-SteamRootPath
    if (-not $steamRoot) {
        return $null
    }

    foreach ($library in (Get-SteamLibraryPaths -SteamRoot $steamRoot)) {
        $manifestPath = Join-Path -Path $library -ChildPath "steamapps\appmanifest_$appId.acf"
        if (-not (Test-Path -LiteralPath $manifestPath)) {
            continue
        }

        $manifestContent = Get-Content -LiteralPath $manifestPath -Raw -ErrorAction SilentlyContinue
        if ($manifestContent -match '"installdir"\s+"([^"]+)"') {
            $installDir = ($Matches[1] -replace '\\\\', '\').Trim()
            $candidate = Join-Path -Path $library -ChildPath "steamapps\common\$installDir"
            if (Test-Path -LiteralPath $candidate) {
                return $candidate
            }
        }
    }

    return $null
}

function Resolve-XSOverlayTargetDir {
    param([string]$SelectedPath)

    if ([string]::IsNullOrWhiteSpace($SelectedPath) -or -not (Test-Path -LiteralPath $SelectedPath)) {
        return $null
    }

    # Root installation folder
    $appCorePath = Join-Path -Path $SelectedPath -ChildPath "Modules\ApplicationCore"
    if (Test-Path -LiteralPath $appCorePath) {
        return $appCorePath
    }

    # Direct Modules\ApplicationCore folder
    $leaf = Split-Path -Path $SelectedPath -Leaf
    $parent = Split-Path -Path $SelectedPath -Parent
    $parentLeaf = if ($parent) { Split-Path -Path $parent -Leaf } else { "" }

    if ($leaf -ieq "ApplicationCore" -and $parentLeaf -ieq "Modules") {
        $appDll = Join-Path -Path $SelectedPath -ChildPath "XSOverlay.App.dll"
        $origDll = Join-Path -Path $SelectedPath -ChildPath "XSOverlay.App.Original.dll"
        if ((Test-Path -LiteralPath $appDll) -or (Test-Path -LiteralPath $origDll)) {
            return $SelectedPath
        }
    }

    return $null
}

function Select-XSOverlayFolder {
    param([Parameter(Mandatory)][string]$Description)

    $dialog = [System.Windows.Forms.FolderBrowserDialog]::new()
    $dialog.Description = $Description
    $dialog.ShowNewFolderButton = $true

    try {
        if ($dialog.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) {
            throw "Folder selection cancelled."
        }
        return $dialog.SelectedPath
    }
    finally {
        $dialog.Dispose()
    }
}

#endregion

#region Plugin Loader Deployment

$scriptDir = $PSScriptRoot
$hadError = $false

try {
    Write-Log -Message "Starting XSOverlay Plugin Loader deployment..." -Type "Info"

    $targetDir = $null
    $detectedRoot = Get-XSOverlayInstallPath

    if ($detectedRoot) {
        $targetDir = Resolve-XSOverlayTargetDir -SelectedPath $detectedRoot
        if ($targetDir) {
            Write-Log -Message "Auto-detected XSOverlay installation: $($Colors.Cyan)$detectedRoot$($Colors.Reset)" -Type "Success"
            Write-Log -Message "Resolved target directory: $($Colors.Cyan)$targetDir$($Colors.Reset)" -Type "Info"
        }
    }

    if (-not $targetDir) {
        $promptText = "Please select the XSOverlay folder (e.g. D:\Steam\steamapps\common\XSOverlay_Beta)."
        Write-Log -Message "Could not automatically detect XSOverlay installation." -Type "Warning"
        Write-Log -Message $promptText -Type "Interactive"

        while (-not $targetDir) {
            $selectedRoot = Select-XSOverlayFolder -Description $promptText
            $targetDir = Resolve-XSOverlayTargetDir -SelectedPath $selectedRoot

            if ($targetDir) {
                Write-Log -Message "Selected target directory: $($Colors.Cyan)$targetDir$($Colors.Reset)" -Type "Success"
            }
            else {
                Write-Log -Message "Invalid XSOverlay folder: '$selectedRoot' (missing Modules\ApplicationCore)." -Type "Error"
            }
        }
    }

    # Deploy plugins
    $pluginsSource = Join-Path -Path $scriptDir -ChildPath "plugins"
    $pluginsTarget = Join-Path -Path $targetDir -ChildPath "plugins"

    if (Test-Path -LiteralPath $pluginsSource) {
        New-Item -ItemType Directory -Force -Path $pluginsTarget | Out-Null
        Copy-Item -Path (Join-Path -Path $pluginsSource -ChildPath "*") -Destination $pluginsTarget -Recurse -Force
        Write-Log -Message "Deployed plugins folder -> $pluginsTarget" -Type "Success"
    }
    else {
        Write-Log -Message "Plugins folder not found at $pluginsSource" -Type "Warning"
    }

    # Stop running processes
    Write-Log -Message "Stopping running XSOverlay processes..." -Type "Action"
    Get-Process -Name "*XSOverlay*" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Get-Process -Name "Vuplex WebView" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 1

    # Copy untrimmed .NET 10 runtime DLLs if installed
    $netCoreBase = Join-Path -Path $env:ProgramFiles -ChildPath "dotnet\shared\Microsoft.NETCore.App"
    if (Test-Path -LiteralPath $netCoreBase) {
        $latestNet10 = Get-ChildItem -Path $netCoreBase -Directory -Filter "10.0.*" -ErrorAction SilentlyContinue |
            Sort-Object -Property { [version]($_.Name -replace '-.*$', '') } -Descending |
            Select-Object -First 1

        if ($latestNet10) {
            Write-Log -Message "Copying untrimmed .NET 10 runtime DLLs to $targetDir..." -Type "Info"
            Copy-Item -Path (Join-Path -Path $latestNet10.FullName -ChildPath "*.dll") -Destination $targetDir -Force
        }
    }

    # Patch XSOverlay.App.dll
    $loaderSourceDll = Join-Path -Path $scriptDir -ChildPath "XSOverlay.App.dll"
    if (-not (Test-Path -LiteralPath $loaderSourceDll)) {
        throw "Plugin loader binary not found at $loaderSourceDll"
    }

    $targetAppDll = Join-Path -Path $targetDir -ChildPath "XSOverlay.App.dll"
    $backupAppDll = Join-Path -Path $targetDir -ChildPath "XSOverlay.App.Original.dll"

    if (Test-Path -LiteralPath $targetAppDll) {
        $currentAssemblyName = [System.Reflection.AssemblyName]::GetAssemblyName($targetAppDll).Name
        if ($currentAssemblyName -ne "xsoverlay-plugin-loader") {
            Copy-Item -LiteralPath $targetAppDll -Destination $backupAppDll -Force
            Write-Log -Message "Backed up original XSOverlay.App.dll -> XSOverlay.App.Original.dll" -Type "Info"
        }
    }

    Copy-Item -LiteralPath $loaderSourceDll -Destination $targetAppDll -Force
    Write-Log -Message "Replaced XSOverlay.App.dll with plugin loader binary." -Type "Success"
    Write-Log -Message "XSOverlay Plugin Loader deployment completed successfully!" -Type "Success"
}
catch {
    $hadError = $true
    Write-Log -Message $_.Exception.Message -Type "Error"
}
finally {
    if ($hadError) {
        Wait-ForEnter
    }
}

#endregion

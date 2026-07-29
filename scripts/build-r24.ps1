$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$solution = Join-Path $root 'mcp-servers-for-revit.sln'
$buildConfiguration = 'Release R24'
$commandSetPackageRoot = Join-Path $root 'plugin/bin/AddIn 2024 Release R24/revit_mcp_plugin/Commands/RevitMCPCommandSet'
$commandSetSourcePath = Join-Path $commandSetPackageRoot '2024'
$commandSetDeploymentRoot = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024\revit_mcp_plugin\Commands\RevitMCPCommandSet'
$commandSetDestinationPath = Join-Path $commandSetDeploymentRoot '2024'
$pluginSourcePath = Join-Path $root 'plugin/bin/Release/2024/RevitMCPPlugin.dll'
$pluginDestinationDir = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024\revit_mcp_plugin'
$pluginDestinationPath = Join-Path $pluginDestinationDir 'RevitMCPPlugin.dll'
$commandsDestinationDir = Join-Path $pluginDestinationDir 'Commands'
$manifestSourcePath = Join-Path $root 'command.json'
$manifestDestinationPath = Join-Path $commandSetDeploymentRoot 'command.json'
$registryDestinationPath = Join-Path $commandsDestinationDir 'commandRegistry.json'

function Write-CommandRegistryFromManifest {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ManifestPath,

        [Parameter(Mandatory = $true)]
        [string]$DestinationPath,

        [string]$CommandSetFolderName = 'RevitMCPCommandSet',

        [string]$RevitVersion = '2024'
    )

    if (-not (Test-Path $ManifestPath)) {
        throw "Command manifest not found at $ManifestPath"
    }

    $manifest = Get-Content -Raw -Path $ManifestPath | ConvertFrom-Json
    $commandEntries = @()

    foreach ($command in $manifest.commands) {
        $relativeAssemblyPath = if (-not [string]::IsNullOrWhiteSpace($command.assemblyPath)) { $command.assemblyPath } else { 'RevitMCPCommandSet.dll' }
        $commandEntries += [pscustomobject]@{
            commandName = $command.commandName
            assemblyPath = "$CommandSetFolderName\{VERSION}\$relativeAssemblyPath"
            enabled = $true
            supportedRevitVersions = @($RevitVersion)
            developer = $manifest.developer
            description = $command.description
        }
    }

    $registry = [pscustomobject]@{
        Commands = $commandEntries
    }

    New-Item -ItemType Directory -Path (Split-Path -Parent $DestinationPath) -Force | Out-Null
    $registry | ConvertTo-Json -Depth 10 | Set-Content -Path $DestinationPath -Encoding UTF8
}

Write-Host "Building $solution ($buildConfiguration)" -ForegroundColor Cyan
Push-Location $root
try {
    dotnet build $solution -c $buildConfiguration
}
finally {
    Pop-Location
}

if (-not (Test-Path $commandSetSourcePath)) {
    throw "Build output not found at $commandSetSourcePath"
}

if (-not (Test-Path $pluginSourcePath)) {
    throw "Plugin DLL not found at $pluginSourcePath"
}

# --- Code Signing Step ---
# --- Code Signing Step ---
Write-Host "Locating signtool.exe..." -ForegroundColor Cyan

$signToolPath = $null
$possiblePaths = @(
    "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe",
    "C:\Program Files\Windows Kits\10\bin\*\x64\signtool.exe"
)

foreach ($pattern in $possiblePaths) {
    $found = Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue | Sort-Object VersionInfo -Descending | Select-Object -First 1
    if ($found) {
        $signToolPath = $found.FullName
        break
    }
}

if (-not $signToolPath) {
    throw "signtool.exe could not be found. Please ensure the Windows 10/11 SDK is installed."
}

Write-Host "Found signtool at: $signToolPath" -ForegroundColor Green
Write-Host "Signing custom plugin assemblies..." -ForegroundColor Cyan

# Only target your specific project output DLLs
$targetDllNames = @("RevitMCPPlugin.dll", "RevitMCPCommandSet.dll","RevitMCPSDK.dll")

$dllsToSign = Get-ChildItem -Path (Join-Path $root 'plugin/bin'), (Join-Path $root 'commandset/bin') -Filter "*.dll" -Recurse | 
    Where-Object { $targetDllNames -contains $_.Name }

foreach ($dll in $dllsToSign) {
    Write-Host "Signing: $($dll.FullName)" -ForegroundColor DarkCyan
    & $signToolPath sign /n "RevitLocalDevCert" /t http://timestamp.digicert.com /fd SHA256 "$($dll.FullName)"
}
# -------------------------
# -------------------------

# Close all Revit processes before copying to avoid file locking issues
Write-Host "Closing all Revit processes..." -ForegroundColor Yellow
Get-Process | Where-Object { $_.ProcessName -like "*Revit*" } | ForEach-Object {
    Write-Host "Stopping process $($_.ProcessName) (PID:$($_.Id))" -ForegroundColor Yellow
    Stop-Process -Id $_.Id -Force
}

# Wait for all Revit processes to fully terminate before copying
Write-Host "Waiting for Revit processes to exit..." -ForegroundColor Yellow
$timeout = 30
$elapsed = 0
while (Get-Process | Where-Object { $_.ProcessName -like "*Revit*" }) {
    if ($elapsed -ge $timeout) {
        Write-Warning "Timeout waiting for Revit processes to close. Proceeding anyway..."
        break
    }
    Start-Sleep -Milliseconds 500
    $elapsed += 0.5
}
if (Get-Process | Where-Object { $_.ProcessName -like "*Revit*" }) {
    Get-Process | Where-Object { $_.ProcessName -like "*Revit*" } | ForEach-Object {
        Write-Host "Force killing remaining Revit process $($_.ProcessName) (PID:$($_.Id))" -ForegroundColor Yellow
        Stop-Process -Id $_.Id -Force
    }
    Start-Sleep -Seconds 2
}

if (-not (Test-Path $manifestSourcePath)) {
    throw "Command manifest not found at $manifestSourcePath"
}

New-Item -ItemType Directory -Path $commandSetDestinationPath -Force | Out-Null
New-Item -ItemType Directory -Path $commandSetDeploymentRoot -Force | Out-Null
New-Item -ItemType Directory -Path $pluginDestinationDir -Force | Out-Null
New-Item -ItemType Directory -Path $commandsDestinationDir -Force | Out-Null


Write-Host "Copying command set build output from $commandSetSourcePath to $commandSetDestinationPath" -ForegroundColor Cyan
Copy-Item -Path (Join-Path $commandSetSourcePath '*') -Destination $commandSetDestinationPath -Recurse -Force

Write-Host "Copying command manifest from $manifestSourcePath to $manifestDestinationPath" -ForegroundColor Cyan
Copy-Item -Path $manifestSourcePath -Destination $manifestDestinationPath -Force

Write-Host "Generating runtime command registry at $registryDestinationPath" -ForegroundColor Cyan
Write-CommandRegistryFromManifest -ManifestPath $manifestSourcePath -DestinationPath $registryDestinationPath
$commandSetDllSource = Join-Path $root 'commandset\bin\Release R24\RevitMCPCommandSet.dll'
Write-Host "Copying command set DLL from $commandSetDllSource to $commandSetDestinationPath" -ForegroundColor Cyan
Copy-Item -Path $commandSetDllSource -Destination $commandSetDestinationPath -Force

try {
    Write-Host "Copying plugin DLL from $pluginSourcePath to $pluginDestinationPath" -ForegroundColor Cyan
    Copy-Item -Path $pluginSourcePath -Destination $pluginDestinationPath -Force
}
catch {
    Write-Warning "Could not overwrite the plugin DLL because it is in use. Close Revit and rerun the script if needed. $($_.Exception.Message)"
}

Write-Host 'Deployment complete.' -ForegroundColor Green
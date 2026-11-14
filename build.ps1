# -NoIcon: published binaries must not embed Grok Bot's icon (xAI artwork); the tray still loads it at runtime from the local install.
param([switch]$NoIcon)
$ErrorActionPreference = 'Stop'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$iconPath = Join-Path $PSScriptRoot 'GrokTray.ico'
$outputPath = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'GrokTray.exe'))
$sourcePath = Join-Path $PSScriptRoot 'GrokTray.cs'

if (-not (Test-Path -LiteralPath $compiler)) {
    Write-Error "C# compiler not found: $compiler"
    exit 1
}

# Only stop an instance using this output file; builds in other directories must leave it running.
$runningHere = @(Get-Process -Name 'GrokTray' -ErrorAction SilentlyContinue | Where-Object {
    [string]::Equals($_.Path, $outputPath, [System.StringComparison]::OrdinalIgnoreCase)
})
if ($runningHere.Count -gt 0 -and (Test-Path -LiteralPath $outputPath)) {
    $bytes = [System.IO.File]::ReadAllBytes($outputPath)
    $oddLength = $bytes.Length - 1 - (($bytes.Length - 1) % 2)
    $supportsTrayOnlyExit = [System.Text.Encoding]::Unicode.GetString($bytes).Contains('GrokTray.ExitTrayOnly') -or
        [System.Text.Encoding]::Unicode.GetString($bytes, 1, $oddLength).Contains('GrokTray.ExitTrayOnly')
    $supportsExit = $supportsTrayOnlyExit -or
        [System.Text.Encoding]::Unicode.GetString($bytes).Contains('GrokTray.Exit') -or
        [System.Text.Encoding]::Unicode.GetString($bytes, 1, $oddLength).Contains('GrokTray.Exit')
    if (-not $supportsExit) {
        Write-Error 'The running GrokTray.exe predates --exit; exit it from the tray menu (that restores the hidden window), then rebuild.'
        exit 1
    }
    $exitArg = if ($supportsTrayOnlyExit) { '--exit-tray-only' } else { '--exit' }
    $exitProcess = Start-Process -FilePath $outputPath -ArgumentList $exitArg -PassThru -Wait
    if ($exitProcess.ExitCode -eq 2) {
        Write-Error "GrokTray did not exit within timeout of $exitArg."
        exit 1
    }
    Write-Host "Stopped the running GrokTray via $exitArg (exit code $($exitProcess.ExitCode))."
}

function Find-BotExecutable {
    $candidates = @(
        @{ Key = 'HKCU:\Software\Classes\grokbot\shell\open\command'; Source = 'HKCU grokbot shell' },
        @{ Key = 'HKLM:\Software\Classes\grokbot\shell\open\command'; Source = 'HKLM grokbot shell' }
    )
    foreach ($candidate in $candidates) {
        try {
            $command = (Get-ItemProperty -LiteralPath $candidate.Key -ErrorAction Stop).'(default)'
            if ($command -match '^\s*"([^"]+)"') {
                $path = $Matches[1]
                if (Test-Path -LiteralPath $path) { return @{ Path = $path; Source = $candidate.Source } }
            }
        }
        catch { }
    }
    $paths = @(
        @{ Path = (Join-Path $env:ProgramFiles 'Grok Bot\Grok Bot.exe'); Source = '%ProgramFiles%' },
        @{ Path = (Join-Path $env:LOCALAPPDATA 'Programs\Grok Bot\Grok Bot.exe'); Source = '%LOCALAPPDATA%\Programs' }
    )
    foreach ($entry in $paths) {
        if (Test-Path -LiteralPath $entry.Path) { return @{ Path = $entry.Path; Source = $entry.Source } }
    }
    return $null
}

$bot = Find-BotExecutable
$hasIcon = $false
$icon = $null
$stream = $null
if ($NoIcon) {
    Write-Host 'Compiling without an embedded icon (-NoIcon).'
}
elseif ($null -eq $bot) {
    Write-Warning 'Grok Bot was not found; compiling without an embedded icon.'
}
else {
    try {
        Add-Type -AssemblyName System.Drawing
        $icon = [System.Drawing.Icon]::ExtractAssociatedIcon($bot.Path)
        if ($null -eq $icon) { throw 'No associated icon returned' }
        $stream = [System.IO.File]::Create($iconPath)
        $icon.Save($stream)
        $hasIcon = $true
        Write-Host "Exported icon from $($bot.Path) ($($bot.Source)): $iconPath"
    }
    catch {
        Write-Warning "Icon export failed; compiling without /win32icon: $($_.Exception.Message)"
    }
    finally {
        if ($null -ne $stream) { $stream.Dispose() }
        if ($null -ne $icon) { $icon.Dispose() }
    }
}

$compilerArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/warn:4',
    '/codepage:65001', "/out:$outputPath",
    '/reference:System.dll', '/reference:System.Core.dll',
    '/reference:System.Drawing.dll', '/reference:System.Windows.Forms.dll'
)
if ($hasIcon) { $compilerArgs += "/win32icon:$iconPath" }
$compilerArgs += $sourcePath
& $compiler @compilerArgs
$compileExit = $LASTEXITCODE
if ($compileExit -ne 0) {
    Write-Host "Compilation failed (exit $compileExit)."
    exit $compileExit
}
$release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release
$config = [System.IO.File]::ReadAllText((Join-Path $PSScriptRoot 'App.config'))
if ($release -lt 528040) { $config = $config.Replace('Version=v4.8', 'Version=v4.7.2') }
[System.IO.File]::WriteAllText("$outputPath.config", $config, [System.Text.UTF8Encoding]::new($false))
Write-Host "Runtime config: $outputPath.config (Framework release $release)"
Write-Host "Built: $outputPath"
exit 0
# Launches Keyless Harness in Web UI mode (if not already running) and opens it in a standalone browser app window.
param(
    [int]$Port = 8787
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$runFile = Join-Path $env:USERPROFILE '.keyless\running.json'

function Test-KeylessHealth([int]$p) {
    try {
        $resp = Invoke-WebRequest -Uri "http://127.0.0.1:$p/health" -TimeoutSec 2 -UseBasicParsing
        return $resp.StatusCode -eq 200 -and $resp.Content.Trim() -eq 'keyless: ok'
    } catch {
        return $false
    }
}

function Find-AppBrowser {
    $candidates = @(
        "$env:ProgramFiles\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Google\Chrome\Application\chrome.exe",
        "$env:LOCALAPPDATA\Google\Chrome\Application\chrome.exe",
        "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
        "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
    )
    foreach ($c in $candidates) {
        if ($c -and (Test-Path $c)) { return $c }
    }
    return $null
}

$activePort = $null
if (Test-Path $runFile) {
    try {
        $info = Get-Content $runFile -Raw | ConvertFrom-Json
        if ($info.pid -and (Get-Process -Id ([int]$info.pid) -ErrorAction SilentlyContinue) -and $info.port) {
            $candidatePort = [int]$info.port
            if (Test-KeylessHealth $candidatePort) { $activePort = $candidatePort }
        }
    } catch { }
}

if (-not $activePort -and (Test-KeylessHealth $Port)) {
    $activePort = $Port
}

if (-not $activePort) {
    $dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet-keyless\dotnet.exe"
    if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

    $dlls = @(
        (Join-Path $root 'src\KeylessHarness\bin\Debug\net8.0\keyless.dll'),
        (Join-Path $root 'src\KeylessHarness\bin\Release\net8.0\keyless.dll')
    ) | Where-Object { Test-Path $_ } | Sort-Object { (Get-Item $_).LastWriteTimeUtc } -Descending
    $dll = $dlls | Select-Object -First 1

    $argList = if ($dll) {
        @($dll, '--no-window', '--no-open', '--port', "$Port")
    } else {
        @('run', '--project', (Join-Path $root 'src\KeylessHarness'), '--', '--no-window', '--no-open', '--port', "$Port")
    }

    Start-Process -FilePath $dotnet -ArgumentList $argList -WorkingDirectory $root -WindowStyle Hidden | Out-Null

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        Start-Sleep -Milliseconds 300
        if (Test-KeylessHealth $Port) { $activePort = $Port; break }
    }
    if (-not $activePort) {
        throw "Keyless Harness did not respond on port $Port within 20 seconds."
    }
}

$appUrl = "http://127.0.0.1:$activePort/app"
$browser = Find-AppBrowser
if ($browser) {
    Start-Process -FilePath $browser -ArgumentList @("--app=$appUrl") | Out-Null
} else {
    Start-Process $appUrl | Out-Null
}

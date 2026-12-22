param(
    [switch]$SkipBuild,
    [string]$VPackPath = "",
    [int]$Port = 18765
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $RepoRoot

if ([string]::IsNullOrWhiteSpace($VPackPath)) {
    $VPackPath = Join-Path $RepoRoot "workspace\releases\genshin_chapter_10283_v1.vpack"
}
if (-not (Test-Path $VPackPath)) {
    throw "Voice pack not found: $VPackPath"
}

$EdgeCandidates = @(
    "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    "C:\Program Files\Microsoft\Edge\Application\msedge.exe",
    "C:\Program Files\Google\Chrome\Application\chrome.exe"
)
$BrowserExe = $EdgeCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $BrowserExe) {
    throw "Edge/Chrome executable not found."
}

if (-not $SkipBuild) {
    Write-Host "[1/4] Building QuestDub.App..." -ForegroundColor Cyan
    dotnet build "$RepoRoot\client\QuestDub.App\QuestDub.App.csproj" -c Debug --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw "dotnet build failed." }
}

# Start simulator HTTP server if port is not already open
$StartedServer = $null
$PortOpen = $false
try {
    $tcp = New-Object System.Net.Sockets.TcpClient
    $tcp.Connect("127.0.0.1", $Port)
    $tcp.Close()
    $PortOpen = $true
} catch {
    $PortOpen = $false
}

if (-not $PortOpen) {
    Write-Host "[2/4] Starting local simulator HTTP server on 127.0.0.1:$Port..." -ForegroundColor Cyan
    $StartedServer = Start-Process -FilePath "python" -ArgumentList "-m", "http.server", "$Port", "--bind", "127.0.0.1" -WorkingDirectory $RepoRoot -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 900
} else {
    Write-Host "[2/4] Reusing local simulator HTTP server on 127.0.0.1:$Port" -ForegroundColor DarkGray
}

try {
    $BaseUrl = "http://127.0.0.1:$Port/tools/genshin_simulator/live_test.html"
    $ShotDir = Join-Path $RepoRoot "workspace\logs\reg_shots"
    if (Test-Path $ShotDir) { Remove-Item $ShotDir -Recurse -Force }
    New-Item -ItemType Directory -Path $ShotDir -Force | Out-Null

    $Shots = @(
        @{ File = "S1_0.png";  Query = "chapter=10283&scenario=S1&phase=0" },
        @{ File = "S1_1.png";  Query = "chapter=10283&scenario=S1&phase=1" },
        @{ File = "S1_2.png";  Query = "chapter=10283&scenario=S1&phase=2" },
        @{ File = "S2_0.png";  Query = "chapter=10283&scenario=S2" },
        @{ File = "S3_0.png";  Query = "chapter=10283&idx=111" },
        @{ File = "S3_1.png";  Query = "chapter=10283&idx=259" },
        @{ File = "S4_0.png";  Query = "chapter=10283&scenario=S4" },
        @{ File = "S5_0.png";  Query = "chapter=10283&scenario=S5&phase=0" },
        @{ File = "S5_1.png";  Query = "chapter=10283&scenario=S5&phase=1" },
        @{ File = "S6_0.png";  Query = "chapter=10283&scenario=S6&phase=3" },
        @{ File = "S7_0.png";  Query = "chapter=10283&scenario=S7&phase=0" },
        @{ File = "S7_1.png";  Query = "chapter=10283&scenario=S7&phase=1" },
        @{ File = "S8_0.png";  Query = "chapter=10283&scenario=S8&phase=0" },
        @{ File = "S8_1.png";  Query = "chapter=10283&scenario=S8&phase=1" },
        @{ File = "S8_2.png";  Query = "chapter=10283&scenario=S8&phase=2" },
        @{ File = "S9_0.png";  Query = "chapter=10283&scenario=S9" },
        @{ File = "S10_0.png"; Query = "chapter=10283&scenario=S10" }
    )

    Write-Host "[3/4] Rendering $($Shots.Count) headless Chromium frames (1280x720)..." -ForegroundColor Cyan
    foreach ($s in $Shots) {
        $outPng = Join-Path $ShotDir $s.File
        $url = "$BaseUrl`?$($s.Query)"
        $proc = Start-Process -FilePath $BrowserExe -ArgumentList "--headless", "--disable-gpu", "--hide-scrollbars", "--virtual-time-budget=1200", "--window-size=1280,720", "--screenshot=$outPng", $url -NoNewWindow -PassThru -Wait
        if (-not (Test-Path $outPng) -or (Get-Item $outPng).Length -lt 1024) {
            throw "Failed to render frame $($s.File) from $url"
        }
    }

    Write-Host "[4/4] Running VoxQuest.exe --regression..." -ForegroundColor Cyan
    $ExePath = Join-Path $RepoRoot "client\QuestDub.App\bin\Debug\net9.0-windows10.0.19041.0\VoxQuest.exe"
    $p = Start-Process -FilePath $ExePath -ArgumentList "--regression", $VPackPath, $BaseUrl -Wait -PassThru
    $ReportPath = Join-Path $RepoRoot "workspace\logs\regression_report.md"
    if (Test-Path $ReportPath) {
        Write-Host ""
        Get-Content $ReportPath -Encoding UTF8
    }
    exit $p.ExitCode
} finally {
    if ($StartedServer -and -not $StartedServer.HasExited) {
        Stop-Process -Id $StartedServer.Id -Force -ErrorAction SilentlyContinue
    }
}

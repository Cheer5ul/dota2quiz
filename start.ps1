# Opens a public HTTPS tunnel to localhost:5080 and runs the bot with MINIAPP_URL set.
# Tries a Cloudflare quick tunnel first, then localhost.run (ssh) if Cloudflare refuses (429) or its address does not resolve.
# The token comes from the TELEGRAM_BOT_TOKEN environment variable (set it once, see README).
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $env:TELEGRAM_BOT_TOKEN) {
    $env:TELEGRAM_BOT_TOKEN = [Environment]::GetEnvironmentVariable('TELEGRAM_BOT_TOKEN', 'User')
}
if (-not $env:TELEGRAM_BOT_TOKEN) {
    $secure = Read-Host 'Bot token' -AsSecureString
    $env:TELEGRAM_BOT_TOKEN = [Net.NetworkCredential]::new('', $secure).Password
}

function Wait-Resolvable([string]$hostName, [int]$seconds) {
    for ($i = 0; $i -lt $seconds; $i += 3) {
        try { $null = Resolve-DnsName $hostName -Server 1.1.1.1 -DnsOnly -ErrorAction Stop; return $true } catch { Start-Sleep 3 }
    }
    return $false
}

function Start-Cloudflare {
    $exe = (Get-Command cloudflared -ErrorAction SilentlyContinue).Source
    if (-not $exe) { $exe = "${env:ProgramFiles(x86)}\cloudflared\cloudflared.exe" }
    if (-not (Test-Path $exe)) { Write-Host 'cloudflared not installed, skipping' -ForegroundColor Yellow; return $null }

    $log = Join-Path $env:TEMP 'dqb-cloudflared.log'
    Remove-Item $log -ErrorAction SilentlyContinue
    $p = Start-Process $exe -ArgumentList 'tunnel', '--url', 'http://localhost:5080' `
        -RedirectStandardError $log -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep 1
        if (-not (Test-Path $log)) { continue }
        $m = Select-String -Path $log -Pattern 'https://([a-z0-9-]+\.trycloudflare\.com)' | Select-Object -First 1
        if ($m) {
            # A quick tunnel sometimes registers without a DNS record: check before giving the address to Telegram.
            if (Wait-Resolvable $m.Matches[0].Groups[1].Value 45) { return @{ Url = $m.Matches[0].Value; Process = $p } }
            break
        }
        if (Select-String -Path $log -Pattern 'status 429|failed' -Quiet) { break }
    }
    Write-Host "Cloudflare tunnel failed: $((Get-Content $log -Tail 1 -ErrorAction SilentlyContinue))" -ForegroundColor Yellow
    Stop-Process -Id $p.Id -ErrorAction SilentlyContinue
    return $null
}

function Start-LocalhostRun {
    $log = Join-Path $env:TEMP 'dqb-lhr.log'
    Remove-Item $log, "$log.err" -ErrorAction SilentlyContinue
    $p = Start-Process ssh -ArgumentList '-T', '-o', 'StrictHostKeyChecking=accept-new', '-o', 'ServerAliveInterval=30',
        '-R', '80:127.0.0.1:5080', 'nokey@localhost.run', '--', '--output', 'json' `
        -RedirectStandardOutput $log -RedirectStandardError "$log.err" -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep 1
        $m = Select-String -Path $log -Pattern '"subject":"([a-z0-9]+\.app\.lhr\.life)"' -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($m) { return @{ Url = "https://$($m.Matches[0].Groups[1].Value)"; Process = $p } }
    }
    Write-Host 'localhost.run tunnel failed' -ForegroundColor Yellow
    Stop-Process -Id $p.Id -ErrorAction SilentlyContinue
    return $null
}

function Start-Tailscale {
    # Permanent https://<machine>.<tailnet>.ts.net address; needs Tailscale installed, logged in and Funnel allowed once.
    $exe = (Get-Command tailscale -ErrorAction SilentlyContinue).Source
    if (-not $exe) { $exe = "$env:ProgramFiles\Tailscale\tailscale.exe" }
    if (-not (Test-Path $exe)) { return $null }
    $dns = ((& $exe status --json | ConvertFrom-Json).Self.DNSName).TrimEnd('.')
    if (-not $dns) { return $null }
    & $exe funnel --bg 5080 | Out-Host
    if ($LASTEXITCODE -ne 0) { Write-Host 'Tailscale Funnel failed' -ForegroundColor Yellow; return $null }
    return @{ Url = "https://$dns"; Process = $null }
}

$tunnel = Start-Tailscale
if (-not $tunnel) { $tunnel = Start-Cloudflare }
if (-not $tunnel) { $tunnel = Start-LocalhostRun }
if (-not $tunnel) { throw 'No tunnel could be opened. Try again in a few minutes.' }

try {
    Write-Host "Mini App: $($tunnel.Url)" -ForegroundColor Green
    $env:MINIAPP_URL = $tunnel.Url
    dotnet run
}
finally {
    if ($tunnel.Process) { Stop-Process -Id $tunnel.Process.Id -ErrorAction SilentlyContinue }
}

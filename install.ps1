# File2Srv installer: downloads the latest release, replaces a running copy and starts it.
#
#   irm https://raw.githubusercontent.com/susoev/file2srv/main/install.ps1 | iex
#
# Custom folder (default: %LOCALAPPDATA%\Programs\File2Srv):
#   $env:FILE2SRV_DIR = 'C:\Tools\File2Srv'; irm https://raw.githubusercontent.com/susoev/file2srv/main/install.ps1 | iex
#
# Running it again updates File2Srv to the latest release.

& {
    $ErrorActionPreference = 'Stop'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

    $dir = $env:FILE2SRV_DIR
    if (-not $dir) { $dir = Join-Path $env:LOCALAPPDATA 'Programs\File2Srv' }
    $exe = Join-Path $dir 'File2Srv.exe'
    $tmp = Join-Path $dir 'File2Srv.download'
    $url = 'https://github.com/susoev/file2srv/releases/latest/download/File2Srv.exe'

    Write-Host "File2Srv -> $dir"
    New-Item -ItemType Directory -Force -Path $dir | Out-Null

    Write-Host 'Downloading the latest release...'
    Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $tmp
    if ((Get-Item $tmp).Length -lt 10KB) { Remove-Item $tmp -Force; throw 'Download looks broken (file too small).' }
    Unblock-File -Path $tmp

    # Stop a running copy so the file can be replaced (an upload in progress will be interrupted).
    $running = Get-Process -Name 'File2Srv', 'File2Srv.new' -ErrorAction SilentlyContinue
    if ($running) {
        Write-Host 'Stopping the running File2Srv...'
        $running | Stop-Process -Force
        Start-Sleep -Seconds 1
    }

    Remove-Item (Join-Path $dir 'File2Srv.new.exe') -Force -ErrorAction SilentlyContinue
    Move-Item -Force -Path $tmp -Destination $exe

    if (-not (Test-Path (Join-Path $env:WINDIR 'System32\OpenSSH\ssh.exe'))) {
        Write-Warning 'OpenSSH client not found. Install it: Settings > System > Optional features > OpenSSH Client.'
    }

    Start-Process -FilePath $exe
    Write-Host ''
    Write-Host 'Done. File2Srv is in the tray and starts with Windows.'
    Write-Host 'Press Ctrl+F2 to open it. Settings: tray icon > Config.'
}

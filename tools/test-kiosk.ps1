# End-to-end test of KioskLauncher on this PC (keyboard lock off, every run stops by itself).
#   dotnet build src -c Release
#   powershell -ExecutionPolicy Bypass -File tools\test-kiosk.ps1
# Puts dist\KioskLauncher together, then:
#   A) supervisor + url.txt: first load, kill the screen process, close its window, edit url.txt
#   B) command-line URL with the server down, then the server comes up: offline retry and recovery
#   C) forced Edge kiosk fallback (--edge): starts, gets supervised, stops on time
# Ends with exit code 1 if something doesn't come back in time.
# Screens are captured by the app itself (--capture-dir), so the test also works without a visible desktop.
param([string]$Work = (Join-Path $env:TEMP 'kiosk-test'))
$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent $PSScriptRoot
$bin   = Join-Path $root 'src\bin\Release\net472'
$dist  = Join-Path $root 'dist\KioskLauncher'
$proof = Join-Path $root 'proof'
$demoDir = Join-Path $root 'demo'
if (Test-Path $proof) { Remove-Item -Recurse -Force $proof }
if (Test-Path $Work) { Remove-Item -Recurse -Force $Work -ErrorAction SilentlyContinue }
New-Item -ItemType Directory -Force $proof, $Work | Out-Null

# ---- assemble the deliverable folder
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }
New-Item -ItemType Directory -Force $dist | Out-Null
Copy-Item "$bin\KioskLauncher.exe", "$bin\KioskLauncher.exe.config", "$bin\Microsoft.Web.WebView2.Core.dll", "$bin\Microsoft.Web.WebView2.WinForms.dll" $dist
Copy-Item "$bin\runtimes" $dist -Recurse
Copy-Item (Join-Path $root 'setup') $dist -Recurse
Copy-Item (Join-Path $root 'README.md') $dist
$exe = Join-Path $dist 'KioskLauncher.exe'

function ScreenPids { @(Get-CimInstance Win32_Process -Filter "Name='KioskLauncher.exe'" | Where-Object { $_.CommandLine -like '*--screen*' } | ForEach-Object { [int]$_.ProcessId }) }
function Count([string]$log, [string]$pattern) { if (Test-Path $log) { @(Select-String -Path $log -SimpleMatch -Pattern $pattern).Count } else { 0 } }
function WaitCount([string]$log, [string]$pattern, [int]$above, [double]$timeout) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  while ($sw.Elapsed.TotalSeconds -lt $timeout) {
    if ((Count $log $pattern) -gt $above) { return [math]::Round($sw.Elapsed.TotalSeconds, 2) }
    Start-Sleep -Milliseconds 100
  }
  return $null
}
function Q([string]$s) { '"' + $s + '"' }
Add-Type -Namespace Win -Name Api -MemberDefinition @'
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
'@
function StopAll { Get-CimInstance Win32_Process -Filter "Name='KioskLauncher.exe'" | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue } }

$results = [ordered]@{}
$demoUrl = ([Uri](Join-Path $demoDir 'lobby-screen.html')).AbsoluteUri

# ---- A) supervisor + url.txt
$logA = Join-Path $Work 'testA.log'
Set-Content -Path (Join-Path $dist 'url.txt') -Encoding UTF8 -Value @('# test screen', "${demoUrl}?screen=1")
$supA = Start-Process -FilePath $exe -ArgumentList @('--no-lockdown', '--exit-after', '60', '--data-dir', (Q (Join-Path $Work 'dataA')), '--log', (Q $logA), '--capture-dir', (Q (Join-Path $proof 'A'))) -PassThru
$results.A_first_load_s = WaitCount $logA 'Page loaded:' 0 25
$null = WaitCount $logA 'Captured' 0 10

$old = ScreenPids
$loaded = Count $logA 'Page loaded:'
Stop-Process -Id $old -Force
$results.A_killed_screen_pid = ($old -join ',')
$results.A_back_after_kill_s = WaitCount $logA 'Page loaded:' $loaded 20

Start-Sleep -Milliseconds 2500
$pidNow = ScreenPids | Select-Object -First 1
$results.A_screen_responding = (Get-Process -Id $pidNow).Responding
# By name, because Windows may add windows of its own to the process.
$window = [Win.Api]::FindWindow([NullString]::Value, 'KioskLauncher')
$results.A_main_window_found = $window -ne [IntPtr]::Zero
$loaded = Count $logA 'Page loaded:'
$results.A_close_message_sent = [Win.Api]::PostMessage($window, 0x10, [IntPtr]::Zero, [IntPtr]::Zero)
$results.A_back_after_close_s = WaitCount $logA 'Page loaded:' $loaded 20

Start-Sleep -Milliseconds 2500
$loaded = Count $logA 'Page loaded:'
$captured = Count $logA 'Captured'
Set-Content -Path (Join-Path $dist 'url.txt') -Encoding UTF8 -Value @('# test screen', "${demoUrl}?screen=2")
$results.A_url_switch_s = WaitCount $logA 'Page loaded:' $loaded 15
$null = WaitCount $logA 'Captured' $captured 10
Stop-Process -Id $supA.Id -Force -ErrorAction SilentlyContinue
StopAll
Start-Sleep -Seconds 1

# ---- B) command-line URL, server down, then up
$port = 8799
$logB = Join-Path $Work 'testB.log'
$supB = Start-Process -FilePath $exe -ArgumentList @('--url', "http://127.0.0.1:$port/lobby-screen.html?screen=3", '--no-lockdown', '--retry-seconds', '3', '--exit-after', '60', '--data-dir', (Q (Join-Path $Work 'dataB')), '--log', (Q $logB), '--capture-dir', (Q (Join-Path $proof 'B'))) -PassThru
$results.B_failure_seen_s = WaitCount $logB 'Page failed to load' 0 20
$null = WaitCount $logB 'Captured' 0 10
$srv = Start-Process -FilePath 'python' -ArgumentList @('-m', 'http.server', "$port", '--bind', '127.0.0.1', '--directory', (Q $demoDir)) -PassThru -WindowStyle Hidden
$results.B_recovered_after_server_up_s = WaitCount $logB 'Page loaded:' 0 25
$captured = Count $logB 'Captured'
$null = WaitCount $logB 'Captured' ($captured) 10
Stop-Process -Id $supB.Id -Force -ErrorAction SilentlyContinue
StopAll
Stop-Process -Id $srv.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1

# ---- C) forced Edge kiosk fallback
$logC = Join-Path $Work 'testC.log'
$supC = Start-Process -FilePath $exe -ArgumentList @('--edge', '--url', "${demoUrl}?screen=4", '--exit-after', '14', '--data-dir', (Q (Join-Path $Work 'dataC')), '--log', (Q $logC)) -PassThru
Start-Sleep -Seconds 7
$results.C_edge_kiosk_browser_running = @(Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object { $_.CommandLine -like '*EdgeKioskProfile*' -and $_.CommandLine -notlike '*--type=*' }).Count
$supC.WaitForExit(25000) | Out-Null
Start-Sleep -Seconds 3
$results.C_edge_left_after_stop = @(Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" | Where-Object { $_.CommandLine -like '*EdgeKioskProfile*' }).Count

# ---- report
$results.captures = (Get-ChildItem $proof -Recurse -Filter *.png | ForEach-Object { $_.FullName.Substring($proof.Length + 1) }) -join '; '
$results.files = (Get-ChildItem $dist -Recurse -File | ForEach-Object { '{0} ({1:N0} bytes)' -f $_.FullName.Substring($dist.Length + 1), $_.Length }) -join '; '
$results | ConvertTo-Json | Set-Content -Path (Join-Path $proof 'test-results.json') -Encoding UTF8
Copy-Item $logA, $logB, $logC $proof -ErrorAction SilentlyContinue
$results | ConvertTo-Json
"---- testA.log"; Get-Content $logA
"---- testB.log"; Get-Content $logB
"---- testC.log"; Get-Content $logC

# ---- verdict
$limits = [ordered]@{
  A_first_load_s = 25; A_back_after_kill_s = 8; A_back_after_close_s = 8; A_url_switch_s = 4
  B_failure_seen_s = 20; B_recovered_after_server_up_s = 10
}
$failed = @($limits.Keys | Where-Object { $null -eq $results[$_] -or $results[$_] -gt $limits[$_] })
$failed += @('A_screen_responding', 'A_main_window_found', 'A_close_message_sent' | Where-Object { -not $results[$_] })
if ($results.C_edge_kiosk_browser_running -ne 1) { $failed += 'C_edge_kiosk_browser_running' }
if ($results.C_edge_left_after_stop -ne 0) { $failed += 'C_edge_left_after_stop' }
if ($failed) { "FAILED: $($failed -join ', ')"; exit 1 }
'All checks passed.'

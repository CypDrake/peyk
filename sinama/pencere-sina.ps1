# ASCII only: Windows PowerShell 5.1 reads BOM-less UTF-8 scripts in the system code page.
#
# Window-to-window test on one computer, over 127.0.0.1 (no firewall prompt, nothing leaves the machine).
# For each view (normal, 125 % display scale, large text) it starts a receiver window and a sender window,
# sends 400 small files plus one 60 MB file, compares SHA-256 of every file and prints the windows' logs.
# The TASMA line in a log reports how many pixels a status text is clipped by; it must be 0.
#
# Usage:
#   dotnet build uygulama\Peyk.csproj -c Release
#   powershell -ExecutionPolicy Bypass -File sinama\pencere-sina.ps1 -Exe <path to the built Peyk.exe> [-Dil en]
#
# -Dil tr|en  interface language of the test windows (text lengths differ, so run it once per language).
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [ValidateSet('tr', 'en')][string]$Dil = 'tr',
    [string]$Work = (Join-Path ([System.IO.Path]::GetTempPath()) 'peyk-pencere-sina')
)

$ErrorActionPreference = 'Stop'
$src = Join-Path $Work 'kaynak'
$out = Join-Path $Work 'cikti'
Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $src, $out | Out-Null

$rnd = New-Object System.Random 7
for ($i = 0; $i -lt 400; $i++) {
    $dir = Join-Path $src ("klasor{0}" -f ($i % 8))
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
    $bytes = New-Object byte[] ($rnd.Next(200, 40000))
    $rnd.NextBytes($bytes)
    [System.IO.File]::WriteAllBytes((Join-Path $dir ("dosya{0}.bin" -f $i)), $bytes)
}
$big = New-Object byte[] (60MB)
$rnd.NextBytes($big)
[System.IO.File]::WriteAllBytes((Join-Path $src 'buyuk.bin'), $big)

function Get-Tree([string]$root) {
    $map = @{}
    Get-ChildItem $root -Recurse -File | ForEach-Object {
        $map[$_.FullName.Substring($root.Length).TrimStart('\')] = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
    $map
}
$expected = Get-Tree $src

# The receiver's pairing code; the windows share the settings folder of the current user.
$codeFile = Join-Path $env:APPDATA 'Peyk\kod.txt'
if (-not (Test-Path $codeFile)) {
    $first = Start-Process -FilePath $Exe -ArgumentList @('--dogrudan', '--port', '47657', '--oto-yerel', '--oto-bekle', '1', '--oto-gunluk', "`"$out\ilk.txt`"") -PassThru
    [void]$first.WaitForExit(30000)
}
$code = (Get-Content $codeFile -TotalCount 1).Trim()

$failed = 0
foreach ($view in @(@('normal', '--oto-olcek', '1'), @('olcek125', '--oto-olcek', '1.25'), @('buyukyazi', '--oto-yazi', '14.6'))) {
    $name = $view[0]
    $dst = Join-Path $Work "alim-$name"
    New-Item -ItemType Directory -Force -Path $dst | Out-Null

    $recv = Start-Process -FilePath $Exe -PassThru -ArgumentList @('--dogrudan', '--dil', $Dil, '--port', '47655', '--oto-yerel', $view[1], $view[2],
        '--oto-klasor', "`"$dst`"", '--oto-bekle', '8', '--goruntu', "`"$out\alici-$name.png`"", '--oto-gunluk', "`"$out\alici-$name.txt`"")
    Start-Sleep -Seconds 3
    $send = Start-Process -FilePath $Exe -PassThru -ArgumentList @('--dogrudan', '--dil', $Dil, '--port', '47656', '--oto-yerel', $view[1], $view[2],
        '--oto-gonder', "`"$src`"", '--oto-adres', '127.0.0.1:47655', '--oto-kod', $code,
        '--goruntu', "`"$out\gonderen-$name.png`"", '--oto-gunluk', "`"$out\gonderen-$name.txt`"")
    if (-not $send.WaitForExit(60000)) { $send.Kill() }
    if (-not $recv.WaitForExit(40000)) { $recv.Kill() }

    $got = Get-Tree (Join-Path $dst 'kaynak')
    $bad = 0
    foreach ($key in $expected.Keys) { if ($got[$key] -ne $expected[$key]) { $bad++ } }
    $clipped = @(Get-Content "$out\gonderen-$name.txt", "$out\alici-$name.txt" -Encoding UTF8 | Where-Object { $_ -match '^TASMA' -and $_ -notmatch 'gonderim 0 px, alim 0 px' }).Count
    $ok = $send.ExitCode -eq 0 -and $recv.ExitCode -eq 0 -and $bad -eq 0 -and $got.Count -eq $expected.Count -and $clipped -eq 0
    if (-not $ok) { $failed++ }
    "{0} {1,-10} {2}  (sender exit {3}, receiver exit {4}, files {5}/{6}, different {7}, clipped status texts {8})" -f $Dil, $name,
        $(if ($ok) { 'PASSED' } else { 'FAILED' }), $send.ExitCode, $recv.ExitCode, $got.Count, $expected.Count, $bad, $clipped
}

# Keep the logs and screenshots, drop the test data (about 250 MB).
Remove-Item $src -Recurse -Force -ErrorAction SilentlyContinue
Get-ChildItem $Work -Directory -Filter 'alim-*' | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

"Logs and screenshots: $out"
exit $failed

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scratch = New-Item -ItemType Directory (Join-Path $PSScriptRoot ('history-build-' + [Guid]::NewGuid().ToString('N')))
$exe = Join-Path $scratch.FullName 'history-check.exe'
$sources = @((Join-Path $PSScriptRoot 'HistoryCheck.cs'), (Join-Path $root 'windows/ClipHistory.cs'), (Join-Path $root 'windows/Wire.cs'))
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /codepage:65001 "/out:$exe" $sources
if ($LASTEXITCODE) { exit $LASTEXITCODE }
& $exe $scratch.FullName
if ($LASTEXITCODE) { exit $LASTEXITCODE }
$java = 'tests/AndroidHistoryCheck.java', 'android/src/clip/ClipHistory.java', 'android/src/clip/SyncClient.java',
    'android/src/clip/TlsLink.java', 'android/src/clip/Wire.java' |
    ForEach-Object { (Resolve-Path (Join-Path $root $_)).Path }
javac --release 17 -encoding UTF-8 -d $scratch.FullName $java
if ($LASTEXITCODE) { exit $LASTEXITCODE }
java -cp $scratch.FullName clip.AndroidHistoryCheck $scratch.FullName
exit $LASTEXITCODE

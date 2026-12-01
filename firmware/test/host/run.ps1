# Build and run the padcore unit tests on the PC with gcc (MinGW).
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$core = Join-Path $here '..\..\components\padcore'
$out = Join-Path $here 'build'
New-Item -ItemType Directory -Force $out | Out-Null

gcc -std=c11 -Wall -Wextra -Werror -g `
    -I (Join-Path $core 'include') `
    (Join-Path $here 'test_padcore.c') (Join-Path $core 'proto.c') (Join-Path $core 'pad.c') `
    -o (Join-Path $out 'test_padcore.exe')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& (Join-Path $out 'test_padcore.exe')
exit $LASTEXITCODE

# Build and run the padcore unit tests on the PC with gcc.
# Works in Windows PowerShell (MinGW gcc) and in pwsh on Linux (CI).
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$core = Join-Path $here '../../components/padcore'
$out = Join-Path $here 'build'
New-Item -ItemType Directory -Force $out | Out-Null
$exe = Join-Path $out 'test_padcore.exe'

gcc -std=c11 -Wall -Wextra -Werror -g `
    -I (Join-Path $core 'include') `
    (Join-Path $here 'test_padcore.c') (Join-Path $core 'proto.c') (Join-Path $core 'pad.c') (Join-Path $core 'scene.c') -lm `
    -o $exe
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $exe
exit $LASTEXITCODE

# Builds the Apple TV IP module for Crestron 4-Series:
#   1. the SIMPL# library (src/AppleTvIp.Crestron -> AppleTV-IP.clz, Core and BouncyCastle merged in);
#   2. the SIMPL+ module (simplplus/AppleTV-IP.usp), compiled against that library with SPlusCC;
#   3. copies AppleTV-IP.clz, AppleTV-IP.usp and the compiled header AppleTV-IP.ush to dist/
#      (SIMPL Windows lists a SIMPL+ symbol only when its .ush is beside the .usp).
# Fails on any SIMPL+ compiler error. Needs the .NET SDK and SIMPL Windows (for SPlusCC.exe).
#
#   powershell -ExecutionPolicy Bypass -File tools/build_module.ps1

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$splus = Join-Path ${env:ProgramFiles(x86)} 'Crestron\Simpl\SPlusCC.exe'
if (-not (Test-Path $splus)) { throw "SIMPL+ compiler not found: $splus" }

$project = Join-Path $root 'src\AppleTvIp.Crestron'
$clz = Join-Path $project 'bin\Release\net472\AppleTV-IP.clz'
$usp = Join-Path $root 'simplplus\AppleTV-IP.usp'
$dist = Join-Path $root 'dist'

Write-Host '== Building the SIMPL# library'
& dotnet build -c Release $project --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit $LASTEXITCODE)" }
if (-not (Test-Path $clz)) { throw "library not found: $clz" }

Write-Host '== Compiling the SIMPL+ module'
$work = Join-Path ([IO.Path]::GetTempPath()) ('AppleTV-IP-build-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    Copy-Item $clz, $usp -Destination $work
    $stdout = Join-Path $work 'splus.out'
    $stderr = Join-Path $work 'splus.err'
    $target = Join-Path $work 'AppleTV-IP.usp'
    $p = Start-Process -FilePath $splus -ArgumentList @('\rebuild', ('"' + $target + '"'), '\target', 'series4') `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $out = (Get-Content $stdout -Raw) + (Get-Content $stderr -Raw)
    Write-Host $out

    $total = [regex]::Match($out, 'Total Error\(s\):\s*(\d+)')
    if (-not $total.Success) { throw "SIMPL+ compiler printed no error total (exit $($p.ExitCode))" }
    if ([int]$total.Groups[1].Value -ne 0 -or $out -match '\]\s*Error\s+\d+' -or $p.ExitCode -ne 0) {
        throw "SIMPL+ compile failed (exit $($p.ExitCode))"
    }

    $ush = Join-Path $work 'AppleTV-IP.ush'
    if (-not (Test-Path $ush)) { throw "SIMPL+ compiler wrote no header: $ush" }
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    Copy-Item $clz, $usp, $ush -Destination $dist -Force
    Write-Host "== Done: $dist\AppleTV-IP.clz, AppleTV-IP.usp and AppleTV-IP.ush"
}
finally {
    # Never let cleanup hide the real error (or fail a build that already succeeded).
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

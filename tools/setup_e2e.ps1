# Creates .venv-e2e with what tests/e2e/fake_atv.py needs (Windows PowerShell 5.1 or pwsh).
$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$venv = Join-Path $repo ".venv-e2e"
if (-not (Test-Path (Join-Path $venv "Scripts\python.exe"))) {
    python -m venv $venv
    if ($LASTEXITCODE -ne 0) { throw "python -m venv failed" }
}
$py = Join-Path $venv "Scripts\python.exe"
& $py -m pip install --disable-pip-version-check cryptography "srptools<2" pyatv==0.18.0 dnslib
if ($LASTEXITCODE -ne 0) { throw "pip install failed" }
Write-Host "Ready: $py"

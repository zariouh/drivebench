# A disposable GitHub-hosted guest only. Do not modify signing or boot policy.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'This device setup is restricted to the disposable hosted profiling guest.'
}
$installer = Join-Path $env:RUNNER_TEMP 'ViGEmBus_1.22.0.exe'
$url = 'https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe'
curl.exe -fsSL --retry 2 -o $installer $url
if ($LASTEXITCODE -or (Get-FileHash $installer).Hash -ne '89220a7865076b342892f98865f3499fb7c4cfd673159e89d352c360fd014c6a') {
    throw 'ViGEmBus installer digest did not match.'
}
$signature = Get-AuthenticodeSignature $installer
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Nefarius') {
    throw "Unexpected ViGEmBus installer signer or trust status ($($signature.Status))."
}
$setup = Start-Process $installer -ArgumentList @('/quiet','/norestart') -PassThru
if (!$setup.WaitForExit(90000)) { $setup.Kill(); throw 'ViGEmBus installation timed out.' }
$device = Get-PnpDevice -PresentOnly | Where-Object { $_.Status -eq 'OK' -and $_.InstanceId -match 'VIGEM' }
Write-Host "::notice title=Hosted ViGEmBus setup::exit=$($setup.ExitCode); healthy_present_device=$([bool]$device)"
if ($setup.ExitCode -ne 0 -or !$device) { throw 'The hosted guest did not expose a ready ViGEmBus device.' }

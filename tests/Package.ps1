# Generate a clean archive, then run the offline WPF checks on its extracted contents.
param(
    [Parameter(Mandatory)][ValidateSet('win-x64','win-x86')][string]$Runtime,
    [Parameter(Mandatory)][ValidateSet('framework-dependent','self-contained')][string]$Mode,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
[xml]$props = Get-Content Directory.Build.props -Raw
$version = $props.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
$standalone = $Mode -eq 'self-contained'
$suffix = if ($standalone) { '-self-contained' } else { '' }
$base = "Snet.Deploy-v$version-$Runtime$suffix"
$work = Join-Path $Output $base
$package = Join-Path $work 'package'
$extracted = Join-Path $work 'extracted'
$zip = Join-Path $Output "$base.zip"
New-Item -ItemType Directory -Path $work | Out-Null
dotnet publish Snet.Deploy --no-restore -r $Runtime -c Release --self-contained $standalone.ToString().ToLowerInvariant() -o $package
if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
Copy-Item LICENSE,README.md,README.en.md,RELEASING.md,CHANGELOG.md -Destination $package
Copy-Item images -Destination $package -Recurse
$config = @(Get-ChildItem "$package/config" -Force)
if ($config.Count -ne 1 -or $config[0].Name -ne 'registrie.ini') { throw 'Unexpected package config' }
[IO.Compression.ZipFile]::CreateFromDirectory($package, $zip)
[IO.Compression.ZipFile]::ExtractToDirectory($zip, $extracted)
$exe = Join-Path $extracted 'Snet.Deploy.exe'
$bytes = [IO.File]::ReadAllBytes($exe)
$machine = [BitConverter]::ToUInt16($bytes, [BitConverter]::ToInt32($bytes, 60) + 4)
$expected = if ($Runtime -eq 'win-x64') { 0x8664 } else { 0x014c }
if ($machine -ne $expected) { throw 'Wrong executable architecture' }
foreach ($file in 'coreclr.dll','hostfxr.dll','PresentationFramework.dll') {
    if ((Test-Path "$extracted/$file") -ne $standalone) { throw "Runtime mismatch for $file" }
}
$arguments = @('--preview','--smoke')
if (!$standalone) { $arguments += '--en','--light' }
$process = Start-Process $exe -Environment @{ DOTNET_DISABLE_GUI_ERRORS = '1' } -WorkingDirectory $work -ArgumentList $arguments -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(180000)) {
    $process.Kill($true)
    Get-ChildItem "$work/*.png" -Name
    throw "WPF checks timed out for $base"
}
if ($process.ExitCode -ne 0 -or !(Test-Path "$work/win.png")) {
    if (Test-Path "$work/smoke-error.txt") { Get-Content "$work/smoke-error.txt" }
    Get-ChildItem "$work/*.png" -Name
    throw "WPF checks failed for $base (exit $($process.ExitCode))"
}
Get-FileHash $zip | Format-List

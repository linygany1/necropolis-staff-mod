# Собирает версию, подписывает её и кладёт в update\ и dist\. Ничего не публикует.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d{1,5}\.\d{1,5}\.\d{1,5}$')][string]$Version,
    [Parameter(Mandatory)][string]$Game,
    [string]$Key,
    [string]$Out
)
$ErrorActionPreference = 'Stop'
if (-not $Out) { $Out = $PSScriptRoot }
if (-not $Key) { $Key = Join-Path $PSScriptRoot '..\StaffMod-key\private-key.xml' }
$m = Join-Path $Game 'Necropolis_Data\Managed'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = 'mscorlib','System','System.Core','UnityEngine','UnityEngine.UI','Assembly-CSharp','Assembly-CSharp-firstpass','HBSNet' | ForEach-Object { "/r:$m\$_.dll" }
$common = '/noconfig','/nologo','/nostdlib','/target:library','/optimize','/codepage:65001','/langversion:5'
$update = Join-Path $Out 'update'; $dist = Join-Path $Out "dist\NecroStaffMod"
$ver = Join-Path $dist "StaffMod\$Version"
if (Test-Path -LiteralPath $dist) { Remove-Item -LiteralPath $dist -Recurse }
New-Item -ItemType Directory -Force $update, $ver | Out-Null

& $csc @common @refs "/out:$dist\NecroStaffMod.dll" "$PSScriptRoot\src\Loader.cs"; if ($LASTEXITCODE) { exit 1 }
& $csc @common @refs "/out:$ver\core.dll" "$PSScriptRoot\src\Core.cs" "$PSScriptRoot\src\Gesture.cs" "$PSScriptRoot\src\Growth.cs" "$PSScriptRoot\src\Crossbow.cs"; if ($LASTEXITCODE) { exit 1 }

$hash = (Get-FileHash -LiteralPath "$ver\core.dll" -Algorithm SHA256).Hash.ToLower()
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
$rsa.FromXmlString([IO.File]::ReadAllText($Key))
$sig = [Convert]::ToBase64String($rsa.SignData([Text.Encoding]::UTF8.GetBytes("NecroStaffMod|$Version|$hash"), 'SHA1'))
[IO.File]::WriteAllText("$ver\manifest.txt", "$Version`n$hash`n$sig`n")

Copy-Item "$ver\core.dll" "$update\core-$Version.dll" -Force
Copy-Item "$ver\manifest.txt" "$update\manifest.txt" -Force
# Чтобы мод ставился и из архива, скачанного кнопкой Code на GitHub.
Copy-Item "$dist\NecroStaffMod.dll" "$Out\NecroStaffMod.dll" -Force
'Mono.Cecil.dll','install.ps1','install.cmd','uninstall.ps1','uninstall.cmd','README.txt' | ForEach-Object { Copy-Item "$PSScriptRoot\$_" $dist }
Compress-Archive -Path $dist -DestinationPath (Join-Path $Out "dist\NecroStaffMod-$Version.zip") -Force
Write-Host "Собрано: $Version"

param([string]$Game)
$ErrorActionPreference = 'Stop'

function Find-Game {
    $roots = @()
    foreach ($k in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam') {
        $r = Get-ItemProperty -Path $k -ErrorAction SilentlyContinue
        if ($r.SteamPath) { $roots += $r.SteamPath }
        if ($r.InstallPath) { $roots += $r.InstallPath }
    }
    foreach ($root in @($roots)) {
        $vdf = Join-Path $root 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in [regex]::Matches([IO.File]::ReadAllText($vdf), '"(?:path|\d+)"\s+"([^"]+[\\/][^"]*)"')) {
                $roots += $m.Groups[1].Value.Replace('\\', '\')
            }
        }
    }
    foreach ($root in $roots) {
        $g = [IO.Path]::Combine($root, 'steamapps\common\Necropolis')
        if (Test-Path -LiteralPath (Join-Path $g 'Necropolis_Data\Managed\Assembly-CSharp.dll')) { return [IO.Path]::GetFullPath($g) }
    }
}

if (-not $Game) { $Game = Find-Game }
if (-not $Game) { $Game = (Read-Host 'Игра не найдена. Вставь путь к папке Necropolis').Trim('" ') }
$managed = Join-Path $Game 'Necropolis_Data\Managed'
$dll     = Join-Path $managed 'Assembly-CSharp.dll'
$backup  = Join-Path $managed 'Assembly-CSharp.dll.staffmod-backup'
if (-not (Test-Path -LiteralPath $dll)) { Write-Host "Это не папка Necropolis: $Game"; exit 1 }
Write-Host "Игра: $Game"

# Файлы запущенной игры менять нельзя.
$exe = Join-Path $Game 'Necropolis.exe'
if (Get-Process Necropolis -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) {
    Write-Host 'Игра запущена. Закрой её, подожди несколько секунд и повтори.'; exit 2
}

# Загрузка из памяти: Windows не даёт загрузить скачанный из интернета файл напрямую.
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'Mono.Cecil.dll')))
$params = New-Object Mono.Cecil.ReaderParameters
$params.InMemory = $true
$resolver = New-Object Mono.Cecil.DefaultAssemblyResolver
$resolver.AddSearchDirectory($managed)
$params.AssemblyResolver = $resolver
$module = [Mono.Cecil.ModuleDefinition]::ReadModule($dll, $params)
$installed = [bool]($module.AssemblyReferences | Where-Object { $_.Name -eq 'NecroStaffMod' })

if ($installed) {
    if (-not (Test-Path -LiteralPath $backup)) {
        Write-Host 'Нет резервной копии. Проверь файлы игры в Steam, это вернёт оригинал.'; exit 1
    }
    Move-Item -LiteralPath $backup -Destination $dll -Force
} elseif (Test-Path -LiteralPath $backup) {
    # Steam уже вернул свой файл: старую копию поверх него не кладём.
    Remove-Item -LiteralPath $backup
}
$mod = Join-Path $managed 'NecroStaffMod.dll'
if (Test-Path -LiteralPath $mod) { Remove-Item -LiteralPath $mod }
$data = Join-Path $managed 'StaffMod'
if (Test-Path -LiteralPath $data) { Remove-Item -LiteralPath $data -Recurse }
Write-Host 'Готово: мод удалён, игра в исходном виде.'

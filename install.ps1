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

$mod = Join-Path $PSScriptRoot 'NecroStaffMod.dll'
$needed = @($mod)
if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'StaffMod'))) {
    $manifest = Join-Path $PSScriptRoot 'update\manifest.txt'
    $needed += $manifest
    if (Test-Path -LiteralPath $manifest) {
        $version = [IO.File]::ReadAllLines($manifest)[0].Trim()
        $core = Join-Path $PSScriptRoot "update\core-$version.dll"
        $needed += $core
    }
}
foreach ($f in $needed) {
    if (-not (Test-Path -LiteralPath $f)) {
        Write-Host "Нет файла: $f"
        Write-Host 'Распакуй архив целиком и запусти install.cmd из распакованной папки. Игра не изменена.'; exit 1
    }
}
function Copy-Mod {
    $ready = Join-Path $PSScriptRoot 'StaffMod'
    if (Test-Path -LiteralPath $ready) {
        Copy-Item -LiteralPath $ready -Destination $managed -Recurse -Force
    } else {
        # Папка скачана с GitHub целиком: версия мода лежит в update.
        $dir = Join-Path $managed "StaffMod\$version"
        New-Item -ItemType Directory -Force $dir | Out-Null
        Copy-Item -LiteralPath $core -Destination (Join-Path $dir 'core.dll') -Force
        Copy-Item -LiteralPath $manifest -Destination (Join-Path $dir 'manifest.txt') -Force
    }
    Copy-Item -LiteralPath $mod -Destination $managed -Force
    Get-ChildItem -LiteralPath (Join-Path $managed 'StaffMod') -Recurse -File | Unblock-File
    Unblock-File -LiteralPath (Join-Path $managed 'NecroStaffMod.dll')
}
if ($installed) {
    Copy-Mod
    Write-Host 'Готово: мод обновлён.'; exit 0
}

$modModule = [Mono.Cecil.ModuleDefinition]::ReadModule($mod, $params)
$boot  = $modModule.GetType('NecroStaffMod.Loader').Methods | Where-Object { $_.Name -eq 'Boot' }
$awake = $module.GetType('Necro.DataManager').Methods | Where-Object { $_.Name -eq 'Awake' }
$ret = $awake.Body.Instructions[$awake.Body.Instructions.Count - 1]
if ($ret.OpCode.Name -ne 'ret') { throw 'Неизвестная версия игры, ничего не изменено.' }
$il = $awake.Body.GetILProcessor()
$il.InsertBefore($ret, $il.Create([Mono.Cecil.Cil.OpCodes]::Call, $module.ImportReference($boot)))

$tmp = "$dll.staffmod-new"
$module.Write($tmp)
# Здесь файл игры ещё без мода, поэтому копия всегда правильная.
Copy-Item -LiteralPath $dll -Destination $backup -Force
if ((Get-FileHash -LiteralPath $dll).Hash -ne (Get-FileHash -LiteralPath $backup).Hash) { throw 'Не удалось сделать резервную копию.' }
Copy-Mod
Move-Item -LiteralPath $tmp -Destination $dll -Force
Write-Host 'Готово: мод установлен. Запускай игру.'

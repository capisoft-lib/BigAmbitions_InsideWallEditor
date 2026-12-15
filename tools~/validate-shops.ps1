# Use a dedicated, prepared native test project (validate-native.ps1 -PrepareOnly -HostPath ...).
# Default coverage includes all apartment models and T1 through T16. No game launch.
# For UI checks pass the output of capture-toolbar-style.py as -Style.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$HostPath,
    [Parameter(Mandatory)][string]$Game,
    [Parameter(Mandatory)][string]$Dll,
    [Parameter(Mandatory)][string]$Evidence,
    [string]$Style,
    [switch]$Baseline
)
$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath $HostPath).Path
$editor = Join-Path $project 'Assets/Editor'
$asmdef = Join-Path $editor 'InsideWallEditor.NativeValidation.asmdef'
$plugins = Join-Path $project 'Assets/NativeAssemblies'
if (!(Test-Path -LiteralPath "$editor/NativeValidation.cs") -or !(Test-Path -LiteralPath $asmdef) -or
    !(Test-Path -LiteralPath $plugins) -or (Test-Path -LiteralPath "$project/Temp/UnityLockfile")) {
    throw 'Expected an idle Inside Wall Editor native validation host.'
}
$Game = (Resolve-Path -LiteralPath $Game).Path
$Dll = (Resolve-Path -LiteralPath $Dll).Path
$Evidence = (New-Item -ItemType Directory -Path $Evidence -Force).FullName
$config = Get-Content -LiteralPath $asmdef -Raw | ConvertFrom-Json
foreach ($ref in 'Newtonsoft.Json.dll','BigAmbitions.ModAPI.dll','BigAmbitions.Items.dll','BigAmbitions.PlacementSystem.dll') {
    if ($ref -notin $config.precompiledReferences) { $config.precompiledReferences += $ref }
}
if ('Unity.AI.Navigation' -notin $config.references) { $config.references += 'Unity.AI.Navigation' }
$config | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $asmdef -Encoding utf8
foreach ($lib in 'Unity.Animation.Rigging.dll','UnityUIExtensions.dll') {
    Copy-Item -LiteralPath "$Game/Big Ambitions_Data/Managed/$lib" -Destination $plugins
}
foreach ($fixture in 'ShopValidation.cs','ShopToolbarValidation.cs','NavigationValidation.cs','ResidentialValidation.cs','AccessValidation.cs') {
    Copy-Item -LiteralPath "$PSScriptRoot/$fixture" -Destination $editor
}
$label = if ($Baseline) { 'baseline' } else { 'shops' }
$report = Join-Path $Evidence "$label.json"
$work = Split-Path $project -Parent
$arguments = @('-nographics','-job-worker-count','3','-executeMethod','ShopValidation.Run','-modDll',$Dll,
    '-nativeGame',$Game,'-shopReport',$report,'-logFile',"$work/$label.log",'-shops','a1,a2,a3,c1,c2,m1,d2,j1')
# Baseline asserts the reported orphan on the archived 1.0.3 package.
if ($Baseline) { $arguments += '-baseline' }
& unity --json run $project --timeout 360 -- @arguments
if ($LASTEXITCODE -ne 0) { throw "Shop validation failed. See $work/$label.log" }
$result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($result.failed -or !$result.passed -or $result.dllSha256 -ne (Get-FileHash -LiteralPath $Dll).Hash) {
    throw 'Shop report missing, failed or mismatched.'
}
if (!$Baseline) {
    $homes = Join-Path $Evidence 'homes.json'
    $versions = (@('b1','f1','l1','n1') + @(1..16 | ForEach-Object { "t$_" })) -join ','
    & unity --json run $project --timeout 1200 -- -nographics -job-worker-count 3 -executeMethod ResidentialValidation.Run -modDll $Dll -nativeGame $Game -homes $versions -shopReport $homes -logFile "$work/homes.log"
    if ($LASTEXITCODE -ne 0) { throw "Residential validation failed. See $work/homes.log" }
    $result = Get-Content -LiteralPath $homes -Raw | ConvertFrom-Json
    if ($result.failed -or !$result.passed -or $result.dllSha256 -ne (Get-FileHash -LiteralPath $Dll).Hash) {
        throw 'Residential report missing, failed or mismatched.'
    }
    foreach ($version in $versions.Split(',')) {
        if ("$version residential tools" -notin $result.checks) { throw "Missing building $version" }
    }
    $paint = Join-Path $Evidence 'paint-persistence.json'
    & unity --json run $project --timeout 360 -- -nographics -job-worker-count 3 -executeMethod ShopValidation.RunPaintPersistence -modDll $Dll -nativeGame $Game -paintCases 'a2,b1,t12' -shopReport $paint -logFile "$work/paint-persistence.log"
    if ($LASTEXITCODE -ne 0) { throw "Paint persistence validation failed. See $work/paint-persistence.log" }
    $result = Get-Content -LiteralPath $paint -Raw | ConvertFrom-Json
    if ($result.failed -or !$result.passed -or $result.dllSha256 -ne (Get-FileHash -LiteralPath $Dll).Hash) {
        throw 'Paint persistence report missing, failed or mismatched.'
    }
    $access = Join-Path $Evidence 'access.json'
    & unity --json run $project --timeout 1200 -- -nographics -job-worker-count 3 -executeMethod AccessValidation.Run -modDll $Dll -nativeGame $Game -accessCases 'graph,a1,b1,f1,l1,n1,c2,t5,t12,t16' -iterations 40 -shopReport $access -logFile "$work/access.log"
    if ($LASTEXITCODE -ne 0) { throw "Access validation failed. See $work/access.log" }
    $result = Get-Content -LiteralPath $access -Raw | ConvertFrom-Json
    if ($result.failed -or !$result.passed -or $result.dllSha256 -ne (Get-FileHash -LiteralPath $Dll).Hash) {
        throw 'Access report missing, failed or mismatched.'
    }
    $navigation = Join-Path $Evidence 'navigation.json'
    & unity --json run $project --timeout 360 -- -nographics -job-worker-count 3 -executeMethod NavigationValidation.Run -modDll $Dll -reviewReport $navigation -logFile "$work/navigation.log"
    if ($LASTEXITCODE -ne 0) { throw "Navigation validation failed. See $work/navigation.log" }
    $result = Get-Content -LiteralPath $navigation -Raw | ConvertFrom-Json
    if ($result.failed -or !$result.passed -or $result.dllSha256 -ne (Get-FileHash -LiteralPath $Dll).Hash) {
        throw 'Navigation report missing, failed or mismatched.'
    }
}
if ($Style -and !$Baseline) {
    $Style = (Resolve-Path -LiteralPath $Style).Path
    & unity --json run $project --timeout 360 -- -executeMethod ShopToolbarValidation.Run -modDll $Dll -nativeGame $Game -nativeUiStyle $Style -uiEvidence $Evidence -logFile "$work/ui.log"
    if ($LASTEXITCODE -ne 0) { throw "Shop toolbar validation failed. See $work/ui.log" }
}

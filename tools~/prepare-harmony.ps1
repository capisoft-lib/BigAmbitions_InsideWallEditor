param(
    [string]$ArchivePath,
    [string]$GameManagedPath,
    [string]$CecilAssemblyPath
)
$ErrorActionPreference = 'Stop'
if ($GameManagedPath -or $CecilAssemblyPath) {
    if (-not ($GameManagedPath -and $CecilAssemblyPath)) {
        throw 'Supply both -GameManagedPath (Big Ambitions_Data/Managed) and -CecilAssemblyPath (Mono.Cecil.dll).'
    }
    Add-Type -Path (Resolve-Path -LiteralPath $CecilAssemblyPath).Path
    $managed = (Resolve-Path -LiteralPath $GameManagedPath).Path
} else {
    $sdkHelper = Join-Path $PSScriptRoot '../../../../scripts/_project.ps1'
    if (-not (Test-Path -LiteralPath $sdkHelper)) {
        throw 'Supply -GameManagedPath and -CecilAssemblyPath to rebuild Harmony with your local game and Mono.Cecil installation.'
    }
    . $sdkHelper
    Ensure-MonoCecilLoaded
    $managed = Get-BigAmbitionsManagedPath
}
$destination = Join-Path $PSScriptRoot '../Dependencies'
New-Item -ItemType Directory -Path $destination -Force | Out-Null
if (-not $ArchivePath) {
    $ArchivePath = Join-Path ([IO.Path]::GetTempPath()) 'BigAmbitions/inside-wall-editor/Harmony-Fat.2.4.2.0.zip'
    New-Item -ItemType Directory -Path (Split-Path $ArchivePath) -Force | Out-Null
    Invoke-WebRequest 'https://github.com/pardeike/Harmony/releases/download/v2.4.2.0/Harmony-Fat.2.4.2.0.zip' -OutFile $ArchivePath
}
if ((Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash -ne 'A5FC5F9D9640B927D786A0527FAA18BF7AA776788235140C59E9B73DE87A7774') {
    throw 'Unexpected Harmony archive checksum; dependency preparation stopped.'
}
$zip = [IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($ArchivePath))
$stream = [IO.MemoryStream]::new()
try {
    $entry = $zip.GetEntry('net48/0Harmony.dll').Open()
    try { $entry.CopyTo($stream) } finally { $entry.Dispose() }
} finally { $zip.Dispose() }
$stream.Position = 0
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($stream)
$runtimeAssemblies = @{}
$changes = @()
try {
    foreach ($name in @('mscorlib','System','System.Core','System.Numerics','System.Xml','System.Xml.Linq','System.Data','System.IO.Compression')) {
        $path = Join-Path $managed "$name.dll"
        if (Test-Path -LiteralPath $path) { $runtimeAssemblies[$name] = [Mono.Cecil.AssemblyDefinition]::ReadAssembly($path) }
    }
    foreach ($type in $assembly.MainModule.GetTypeReferences()) {
        if ($type.Scope -isnot [Mono.Cecil.AssemblyNameReference] -or -not $runtimeAssemblies.ContainsKey($type.Scope.Name)) { continue }
        if ($runtimeAssemblies[$type.Scope.Name].MainModule.GetType($type.FullName)) { continue }
        # Merged backport types can retain their original assembly scopes.
        if ($assembly.MainModule.GetType($type.FullName)) {
            $changes += "$($type.FullName): $($type.Scope.Name) -> 0Harmony (merged definition)"
            $type.Scope = $assembly.MainModule
            continue
        }
        $owners = @($runtimeAssemblies.Keys | Where-Object { $runtimeAssemblies[$_].MainModule.GetType($type.FullName) })
        if ($owners.Count -ne 1) { throw "Cannot resolve Mono owner for $($type.FullName)" }
        $owner = $owners[0]
        $reference = $assembly.MainModule.AssemblyReferences | Where-Object Name -eq $owner | Select-Object -First 1
        if (-not $reference) {
            $reference = [Mono.Cecil.AssemblyNameReference]::Parse($runtimeAssemblies[$owner].Name.FullName)
            $assembly.MainModule.AssemblyReferences.Add($reference)
        }
        $changes += "$($type.FullName): $($type.Scope.Name) -> $owner"
        $type.Scope = $reference
    }
    $assembly.Name.Name = 'InsideWallEditor.Harmony'
    $assembly.Name.HasPublicKey = $false
    $assembly.Name.PublicKey = [byte[]]@()
    $assembly.MainModule.Name = 'InsideWallEditor.Harmony.dll'
    $assembly.MainModule.Mvid = [guid]'8b6fe52d-635b-4278-99b4-aa8f74cce261'
    $assembly.Write((Join-Path $destination 'InsideWallEditor.Harmony.dll'))
} finally {
    $assembly.Dispose()
    $stream.Dispose()
    foreach ($runtime in $runtimeAssemblies.Values) { $runtime.Dispose() }
}
if (-not $GameManagedPath) { Assert-PlayerRuntimeAssembly (Join-Path $destination 'InsideWallEditor.Harmony.dll') }
$changes | Write-Output
Get-FileHash (Join-Path $destination 'InsideWallEditor.Harmony.dll') -Algorithm SHA256

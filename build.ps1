param()
$ErrorActionPreference = 'Stop'

$modRoot = $PSScriptRoot
$project = Join-Path $modRoot 'src\MagicStorageAutoReload.csproj'
$pkg = Join-Path $modRoot 'build\MagicStorageAutoReload'
$asmOut = Join-Path $pkg '1.7\Assemblies'

Write-Host '[MSAR build] Building MagicStorageAutoReload (Release)...'
& dotnet build $project -c Release -p:GameVersion=1.7 -p:Deploy=false -v minimal -p:NuGetAudit=false
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed with exit code $LASTEXITCODE" }

# Locate the built assembly. The ModSdk writes bin\<version>\<config>\*.dll and
# packages into build\<Mod>\<version>\Assemblies. Prefer the raw bin output and
# never copy a file onto itself.
$dll = $null
$candidate = Join-Path $asmOut 'MagicStorageAutoReload.dll'
$binDll = Join-Path $modRoot 'bin\1.7\Release\MagicStorageAutoReload.dll'
if (Test-Path -LiteralPath $binDll) {
    $dll = $binDll
} else {
    foreach ($binRoot in @((Join-Path $modRoot 'src\bin'), (Join-Path $modRoot 'bin'))) {
        if (Test-Path -LiteralPath $binRoot) {
            $found = Get-ChildItem -LiteralPath $binRoot -Recurse -Filter 'MagicStorageAutoReload.dll' |
                Where-Object { $_.FullName -notlike ($asmOut + '*') } |
                Sort-Object LastWriteTimeUtc -Descending |
                Select-Object -First 1 -ExpandProperty FullName
            if ($found) { $dll = $found; break }
        }
    }
}
if (-not $dll) {
    if (Test-Path -LiteralPath $candidate) { $dll = $candidate }
}
if (-not $dll) { throw 'MagicStorageAutoReload.dll was not produced by the build' }

New-Item -ItemType Directory -Force -Path $asmOut | Out-Null
if (([System.IO.Path]::GetFullPath($dll)) -ne ([System.IO.Path]::GetFullPath($candidate))) {
    Copy-Item -LiteralPath $dll -Destination $asmOut -Force
    $dllDir = Split-Path -Parent $dll
    foreach ($ext in @('pdb', 'xml')) {
        $sidecar = Join-Path $dllDir ('MagicStorageAutoReload.' + $ext)
        if (Test-Path -LiteralPath $sidecar) { Copy-Item -LiteralPath $sidecar -Destination $asmOut -Force }
    }
}

# Package the game-facing assets next to the assemblies (TinyTestMod/RimGas convention).
Copy-Item -Path (Join-Path $modRoot 'Assets\*') -Destination $pkg -Recurse -Force

# Validate every XML file parses, and About.xml carries the required metadata.
$xmlCount = 0
Get-ChildItem $pkg -Recurse -Filter '*.xml' | ForEach-Object {
    $doc = New-Object System.Xml.XmlDocument
    $doc.Load($_.FullName)
    $xmlCount++
}

$about = New-Object System.Xml.XmlDocument
$about.Load((Join-Path $pkg 'About\About.xml'))
$pkgId = [string]$about.ModMetaData.packageId
$versions = @($about.ModMetaData.supportedVersions.li | ForEach-Object { [string]$_ })
$deps = @($about.ModMetaData.modDependencies.li | ForEach-Object { [string]$_.packageId })
$loadAfter = @($about.ModMetaData.loadAfter.li | ForEach-Object { [string]$_ })

if ($pkgId -ne 'local.magicstorageautoreload') { throw "About.xml packageId mismatch: $pkgId" }
if ($versions -notcontains '1.7') { throw 'About.xml supportedVersions does not contain 1.7' }
if ($deps -notcontains 'mjcg.magicstorage') { throw 'About.xml is missing dependency mjcg.magicstorage' }
if ($deps -notcontains 'trigger.TurretAutoReload') { throw 'About.xml is missing dependency trigger.TurretAutoReload' }
if ($loadAfter -notcontains 'mjcg.magicstorage') { throw 'About.xml loadAfter is missing mjcg.magicstorage' }
if ($loadAfter -notcontains 'trigger.TurretAutoReload') { throw 'About.xml loadAfter is missing trigger.TurretAutoReload' }

if (-not (Test-Path -LiteralPath (Join-Path $asmOut 'MagicStorageAutoReload.dll'))) {
    throw 'Assemblies output missing MagicStorageAutoReload.dll'
}

Write-Host ("[MSAR build] OK: packageId=$pkgId, xmlFiles=$xmlCount, output=$asmOut")
exit 0

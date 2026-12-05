# Run from the repository root on Windows with .NET 10 and the Windows SDK installed.
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$baseName = "CMMGuard-v$Version-win-x64"
$temp = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N')))
try {
    $publish = Join-Path $temp.FullName 'publish'
    dotnet publish src/CMMGuard.Windows/CMMGuard.Windows.csproj -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false `
        -p:PublishTrimmed=false -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Windows publication failed.' }

    $files = @(Get-ChildItem -LiteralPath $publish -Force)
    if ($files.Count -ne 1 -or $files[0].Name -cne 'CMMGuard.exe' -or
        $files[0] -isnot [IO.FileInfo] -or $files[0].Length -le 0) {
        throw 'Expected exactly one non-empty CMMGuard.exe. Inspect the publish output for external dependencies.'
    }
    $exe = $files[0]
    $info = $exe.VersionInfo
    if ($info.ProductName -cne 'CMM Guard' -or $info.ProductVersion -cne $Version -or
        $info.FileVersion -cne "$Version.0" -or $info.OriginalFilename -cne 'CMMGuard.dll') {
        throw "Unexpected PE metadata: $($info.ProductName), $($info.ProductVersion), $($info.FileVersion), $($info.OriginalFilename)."
    }
    $managed = 'src/CMMGuard.Windows/bin/Release/net10.0-windows/win-x64/CMMGuard.dll'
    $assembly = [Reflection.AssemblyName]::GetAssemblyName((Resolve-Path $managed).Path)
    if ($assembly.Name -cne 'CMMGuard' -or $assembly.Version.ToString() -cne "$Version.0") {
        throw "Unexpected managed assembly identity: $assembly."
    }

    $pe = [IO.BinaryReader]::new($exe.OpenRead())
    try {
        $pe.BaseStream.Position = 0x3c
        $pe.BaseStream.Position = $pe.ReadUInt32()
        if ($pe.ReadUInt32() -ne 0x00004550 -or $pe.ReadUInt16() -ne 0x8664) {
            throw 'The packaged file is not a Windows x64 PE.'
        }
    }
    finally { $pe.Dispose() }

    $sdk = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
    $mt = Get-ChildItem -Path "$sdk/*/x64/mt.exe" -File |
        Sort-Object -Property { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1
    if (-not $mt) { throw 'Windows SDK manifest tool not found.' }
    $manifestPath = Join-Path $temp.FullName 'published.manifest'
    & $mt.FullName -nologo "-inputresource:$($exe.FullName);#1" "-out:$manifestPath"
    if ($LASTEXITCODE -ne 0) { throw 'Could not extract the elevation manifest from the published executable.' }
    [xml]$manifest = Get-Content -LiteralPath $manifestPath
    $ns = [Xml.XmlNamespaceManager]::new($manifest.NameTable)
    $ns.AddNamespace('asm3', 'urn:schemas-microsoft-com:asm.v3')
    $executionLevel = $manifest.SelectSingleNode('//asm3:requestedExecutionLevel', $ns)
    if ($executionLevel.level -cne 'requireAdministrator' -or $executionLevel.uiAccess -cne 'false') {
        throw 'Expected requireAdministrator with uiAccess disabled in the published executable.'
    }

    $stage = New-Item -ItemType Directory -Path (Join-Path $temp.FullName 'zip')
    Copy-Item -LiteralPath $exe.FullName -Destination (Join-Path $stage.FullName 'CMMGuard.exe')
    Copy-Item -LiteralPath docs/RELEASE_NOTES.md -Destination (Join-Path $stage.FullName 'README.md')

    $dist = New-Item -ItemType Directory -Force -Path 'artifacts/distribution'
    $standalone = Join-Path $dist.FullName "$baseName.exe"
    $archive = Join-Path $dist.FullName "$baseName.zip"
    Copy-Item -LiteralPath $exe.FullName -Destination $standalone
    Compress-Archive -Path "$($stage.FullName)/*" -DestinationPath $archive -Force
    $extracted = Join-Path $temp.FullName 'extracted'
    Expand-Archive -LiteralPath $archive -DestinationPath $extracted
    $entries = @(Get-ChildItem -LiteralPath $extracted -Force | Sort-Object Name)
    if ($entries.Count -ne 2 -or $entries[0].Name -cne 'CMMGuard.exe' -or $entries[1].Name -cne 'README.md' -or
        (Get-FileHash $entries[0].FullName).Hash -cne (Get-FileHash $standalone).Hash -or
        (Get-FileHash $entries[1].FullName).Hash -cne (Get-FileHash docs/RELEASE_NOTES.md).Hash) {
        throw 'ZIP validation failed. Expected the same executable and the release README.'
    }

    $checksums = Get-FileHash -Algorithm SHA256 -LiteralPath $standalone, $archive | ForEach-Object {
        "$($_.Hash.ToLowerInvariant())  $(Split-Path -Leaf $_.Path)"
    }
    [IO.File]::WriteAllText((Join-Path $dist.FullName 'SHA256SUMS.txt'), ($checksums -join "`n") + "`n")

    $summary = "Verified Windows x64 PE, CMM Guard $Version metadata, requireAdministrator manifest, single-file output, ZIP contents and SHA-256 checksums."
    Write-Output $summary
    if ($env:GITHUB_STEP_SUMMARY) { $summary >> $env:GITHUB_STEP_SUMMARY }
}
finally { Remove-Item -LiteralPath $temp.FullName -Recurse -Force }

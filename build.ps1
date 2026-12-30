[CmdletBinding()]
param([switch]$Tests, [switch]$ZipOnly)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
$stageRoot=$null
try {
    if ($Tests) {
        dotnet restore tests/RevSculta.Tests.csproj --configfile NuGet.Config
        if ($LASTEXITCODE) {throw 'Test restore failed.'}
        dotnet build tests/RevSculta.Tests.csproj -c Release --no-restore -p:UseSharedCompilation=false
        if ($LASTEXITCODE) {throw 'Test build failed.'}
        dotnet tests/bin/Release/net8.0-windows/RevSculta.Tests.dll
        if ($LASTEXITCODE) {throw 'Checks failed.'}
    }
    $options=@('-r','win-x64','-p:SelfContained=true','-p:PublishSingleFile=true','-p:EnableSingleFileAnalyzer=false','-p:PublishTrimmed=false','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true','-p:UseSharedCompilation=false')
    dotnet restore src/RevSculta.csproj --configfile NuGet.Config @options
    if ($LASTEXITCODE) {throw 'Restore failed.'}
    # Stage into a new directory so old examples and manuals cannot slip into the ZIP.
    $buildDir=(New-Item -ItemType Directory -Force -Path .build).FullName
    $stageRoot=(New-Item -ItemType Directory -Path (Join-Path $buildDir ("package-"+[guid]::NewGuid().ToString("N")))).FullName
    $stage=Join-Path $stageRoot "RevSculta"
    dotnet publish src/RevSculta.csproj --no-restore -c Release @options -p:DebugType=None -o $stage
    if ($LASTEXITCODE) {throw 'Windows publish failed.'}
    $packages = (Get-Content src/obj/project.assets.json -Raw | ConvertFrom-Json).packageFolders.PSObject.Properties.Name | Select-Object -First 1
    $licenses = New-Item -ItemType Directory -Force -Path (Join-Path $stage "licenses")
    foreach ($pack in @('microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64')) {
        $found = Get-ChildItem (Join-Path $packages $pack) -Directory | Where-Object Name -Like '8.0.*' | Sort-Object {[version]$_.Name} -Descending | Select-Object -First 1
        foreach ($notice in (Get-ChildItem -LiteralPath $found.FullName -File | Where-Object { $_.Name -like 'LICENSE*' -or $_.Name -like 'THIRD-PARTY-NOTICES*'})) {
            Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenses.FullName ($pack+'-'+$notice.Name)) -Force
        }
    }
    if ($Tests) {
        python tests/mcp.py (Join-Path $stage "RevSculta.exe")
        if ($LASTEXITCODE) {throw 'MCP test failed.'}
    }
    New-Item -ItemType Directory -Force -Path dist | Out-Null
    if (-not $ZipOnly) {
        New-Item -ItemType Directory -Force -Path dist/RevSculta | Out-Null
        Copy-Item -Path (Join-Path $stage "*") -Destination dist/RevSculta -Recurse -Force
    }
    Compress-Archive -Path $stage -DestinationPath dist/RevSculta-Windows-x64.zip -CompressionLevel Fastest -Force
} finally {
    Pop-Location
    if ($stageRoot -and (Test-Path -LiteralPath $stageRoot)) {
        $resolved=(Resolve-Path -LiteralPath $stageRoot).Path
        if ((Split-Path -Parent $resolved) -eq $buildDir -and (Split-Path -Leaf $resolved) -match '^package-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}


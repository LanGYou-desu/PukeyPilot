param([string]$UE4SSZip, [switch]$Package)
$ErrorActionPreference='Stop'
$archiveName='UE4SS_v4.0.0-45-gba9c1253.zip'
$expected='96df14849a4416dfda544eb3bc4ee40aca6eff09682b7615a079dda0dd44fd1f'
$cache=Join-Path $PSScriptRoot '.deps'
New-Item -Path $cache -ItemType Directory -Force | Out-Null
if (!$UE4SSZip) {
    $UE4SSZip=Join-Path $cache $archiveName
    if (!(Test-Path -LiteralPath $UE4SSZip -PathType Leaf)) {
        $url="https://github.com/UE4SS-RE/RE-UE4SS/releases/download/experimental2/$archiveName"
        $download=Join-Path $cache "$archiveName.partial"
        Invoke-WebRequest -Uri $url -OutFile $download -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $expected) {
            throw "Unexpected UE4SS download. Supply the pinned archive with -UE4SSZip."
        }
        Copy-Item -LiteralPath $download -Destination $UE4SSZip
        Remove-Item -LiteralPath $download
    }
}
$UE4SSZip=(Resolve-Path -LiteralPath $UE4SSZip).Path
if ((Get-FileHash -LiteralPath $UE4SSZip -Algorithm SHA256).Hash -ne $expected) {
    throw "SHA-256 mismatch. Expected $archiveName."
}
$src=Join-Path $cache 'release'
Expand-Archive -LiteralPath $UE4SSZip -DestinationPath $src -Force
Push-Location $PSScriptRoot
try {
lua Tests/bridge_test.lua Tests/Fixtures
if ($LASTEXITCODE) {throw "Lua adapter test failed"}
$dest=Join-Path $PSScriptRoot 'out'
$publishOptions=@()
if ($Package) {
    $version=([xml](Get-Content -Raw PukeyPilot.csproj)).Project.PropertyGroup.Version
    $runtimeVersion='9.0.23'
    $releaseDir=Join-Path $PSScriptRoot "artifacts\v$version"
    $stage=Join-Path $releaseDir ([Guid]::NewGuid().ToString('N'))
    $dest=Join-Path $stage 'Mods\PukeyPilot'
    $publishOptions=@('-r','win-x64','--self-contained','true',"-p:PortableRuntime=$runtimeVersion",
        '-p:DebugSymbols=false','-p:DebugType=None','-p:ContinuousIntegrationBuild=true')
}
dotnet publish PukeyPilot.csproj -c Release -o $dest @publishOptions
if ($LASTEXITCODE) {throw "publish failed"}
$run=Join-Path $dest Runtime
$ue=Join-Path $run ue4ss
$scripts=Join-Path $ue 'Mods\PukeyPilot\Scripts'
New-Item -ItemType Directory -Force -Path $scripts | Out-Null
Copy-Item "$src\dwmapi.dll" $run
Copy-Item "$src\ue4ss\UE4SS.dll","$src\ue4ss\LICENSE","$src\ue4ss\UE4SS-settings.ini" $ue
New-Item -ItemType Directory -Force -Path "$ue\UE4SS_SDK_Backends" | Out-Null
Copy-Item "$src\ue4ss\UE4SS_SDK_Backends\UE4SS.json" "$ue\UE4SS_SDK_Backends"
Set-Content "$ue\Mods\mods.txt" 'PukeyPilot : 1' -Encoding ASCII
Set-Content "$ue\PukeyPilot.runtime" 'PukeyPilot 4150720' -Encoding ASCII
Copy-Item Bridge\main.lua $scripts
Copy-Item -LiteralPath README.md,卡牌与硬币.md -Destination $dest
Copy-Item -LiteralPath LICENSE -Destination $dest
if ($Package) {
    $config=Get-Content -Raw "$dest\PukeyPilot.runtimeconfig.json" | ConvertFrom-Json
    foreach($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
        $entry=$config.runtimeOptions.includedFrameworks | Where-Object name -eq $framework
        if ($entry.version -ne $runtimeVersion) {throw "Unexpected $framework version"}
    }
    $packages=(Get-Content -Raw obj/project.assets.json | ConvertFrom-Json).project.restore.packagesPath
    $licenses=New-Item -ItemType Directory -Path "$dest\licenses"
    foreach($pack in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
        $folder=Join-Path $packages "$($pack.ToLowerInvariant()).runtime.win-x64\$runtimeVersion"
        $notice=New-Item -ItemType Directory -Path "$licenses\$pack"
        Copy-Item -Path "$folder\LICENSE*","$folder\THIRD-PARTY-NOTICES*" -Destination $notice
        if (!(Get-ChildItem $notice -Filter 'LICENSE*')) { throw "Missing $pack license" }
    }
    Get-Content -Raw -Encoding utf8 '安装说明.txt' | Set-Content "$stage\安装说明.txt" -Encoding utf8BOM
    $zip=Join-Path $releaseDir "PukeyPilot-v$version-win-x64.zip"
    $newZip=Join-Path $releaseDir "$([Guid]::NewGuid()).zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$newZip)
    $check=Join-Path $releaseDir ([Guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($newZip,$check)
    $dest=Join-Path $check 'Mods\PukeyPilot'
}
$test=Start-Process "$dest\PukeyPilot.exe" -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
Get-Content "$dest\self-test.txt"
if ($test.ExitCode) {throw "self-test failed"}
if ($Package) {
    Copy-Item -LiteralPath $newZip -Destination $zip
    $hash=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $(Split-Path $zip -Leaf)" | Set-Content -LiteralPath "$zip.sha256" -Encoding ASCII
    Write-Output "Verified $zip  $hash"
}
} finally {Pop-Location}
